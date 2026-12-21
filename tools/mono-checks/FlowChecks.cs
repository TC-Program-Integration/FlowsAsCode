// Checks of Flows as Code against a fake Dataverse service. See README.md in this folder.
using FlowsAsCode;
using FlowsAsCode.AppCode;
using FlowsAsCode.Forms;
using FlowsAsCode.UI.Guided;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Threading;
using System.Windows.Forms;

/// <summary>Workflow and solution records in memory, with a log of updates and failures to inject</summary>
class FakeService : IOrganizationService
{
    /// <summary>The solution component type of a cloud flow</summary>
    public const int FlowComponent = 29;
    /// <summary>The solution component type of a connection reference</summary>
    public const int ConnectionReferenceComponent = 10;

    public Dictionary<Guid, Entity> Records = new Dictionary<Guid, Entity>();
    public List<string> Log = new List<string>();
    /// <summary>Every request sent through Execute, in order, for the checks that look at what was sent</summary>
    public List<OrganizationRequest> Requests = new List<OrganizationRequest>();
    /// <summary>Failure to inject into the solution requests (add and remove), or null</summary>
    public Func<OrganizationRequest, Exception> FailRequest = r => null;
    public Func<Entity, Exception> FailUpdate = e => null;
    public int PageSize = 500;
    public List<QueryExpression> Queries = new List<QueryExpression>();
    public Func<QueryExpression, Exception> FailQuery = q => null;
    public Func<Entity, Exception> FailCreate = e => null;
    public Dictionary<Guid, string> CreatedInSolution = new Dictionary<Guid, string>();
    public Dictionary<string, Guid> SolutionIds = new Dictionary<string, Guid>();

    public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
    {
        var e = new Entity(entityName, id);
        foreach (var a in Records[id].Attributes) e[a.Key] = a.Value;
        return e;
    }

    public void Update(Entity entity)
    {
        var error = FailUpdate(entity);
        var what = entity.Contains("clientdata") ? "clientdata"
            : entity.Contains("statecode") ? "state=" + entity.GetAttributeValue<OptionSetValue>("statecode").Value
            : entity.LogicalName == "connectionreference" && entity.Contains("connectionid") ? "connectionid=" + (entity.GetAttributeValue<string>("connectionid") ?? "null")
            : "?";
        if (error != null) { Log.Add("FAILED " + what); throw error; }
        Log.Add(what);
        foreach (var a in entity.Attributes) Records[entity.Id][a.Key] = a.Value;
    }

    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        var qe = (QueryExpression)query;
        Queries.Add(qe);
        var failure = FailQuery(qe);
        if (failure != null) throw failure;
        var result = new EntityCollection();
        IEnumerable<Entity> rows = Records.Values.Where(r => r.LogicalName == qe.EntityName);
        if (qe.EntityName == "flowrun")
        {
            // Like the flowrun elastic table: filter on workflow, starttime and status, newest first
            foreach (var c in qe.Criteria.Conditions)
            {
                var cond = c;
                if (cond.AttributeName == "workflow" && cond.Operator == ConditionOperator.In)
                    rows = rows.Where(r => cond.Values.Contains(r.GetAttributeValue<EntityReference>("workflow").Id));
                else if (cond.AttributeName == "starttime" && cond.Operator == ConditionOperator.GreaterEqual)
                    rows = rows.Where(r => r.GetAttributeValue<DateTime>("starttime") >= (DateTime)cond.Values[0]);
                else if (cond.AttributeName == "status" && cond.Operator == ConditionOperator.Equal)
                    rows = rows.Where(r => r.GetAttributeValue<string>("status") == (string)cond.Values[0]);
                else throw new NotSupportedException("flowrun condition " + cond.AttributeName);
            }
            rows = rows.OrderByDescending(r => r.GetAttributeValue<DateTime>("starttime"));
        }
        if (qe.EntityName == "workflow")
        {
            var categoryCondition = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "category");
            if (categoryCondition != null)
            {
                var category = (int)categoryCondition.Values[0];
                rows = rows.Where(r => r.GetAttributeValue<OptionSetValue>("category").Value == category);
            }
            var idCondition = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "workflowid" && c.Operator == ConditionOperator.Equal);
            if (idCondition != null)
            {
                var wanted = (Guid)idCondition.Values[0];
                rows = rows.Where(r => r.Id == wanted);
            }
            var link = qe.LinkEntities.FirstOrDefault();
            if (link != null)
            {
                var solutionId = (Guid)link.LinkCriteria.Conditions[0].Values[0];
                rows = rows.Where(r => IsMember(r.Id, solutionId, FlowComponent));
            }
            rows = rows.OrderBy(r => r.GetAttributeValue<string>("name"));
        }
        else if (qe.EntityName != "flowrun")
        {
            // Other tables: each condition filters on its column, compared as text without case
            foreach (var condition in qe.Criteria.Conditions)
            {
                var column = condition.AttributeName;
                var wanted = condition.Values.Select(v => Convert.ToString(v)).ToList();
                if (condition.Operator != ConditionOperator.Equal && condition.Operator != ConditionOperator.In)
                    throw new NotSupportedException(qe.EntityName + " condition " + column + " " + condition.Operator);
                rows = rows.Where(r => wanted.Any(w => string.Equals(w, Convert.ToString(r[column]), StringComparison.OrdinalIgnoreCase)));
            }
            var link = qe.LinkEntities.FirstOrDefault(l => l.LinkToEntityName == "solutioncomponent");
            if (link != null)
            {
                var solutionId = (Guid)link.LinkCriteria.Conditions.First(c => c.AttributeName == "solutionid").Values[0];
                var typeCond = link.LinkCriteria.Conditions.FirstOrDefault(c => c.AttributeName == "componenttype");
                var type = typeCond != null ? Convert.ToInt32(typeCond.Values[0]) : ConnectionReferenceComponent;
                rows = rows.Where(r => IsMember(r.Id, solutionId, type));
            }
        }
        if (qe.TopCount.HasValue) rows = rows.Take(qe.TopCount.Value);

        var all = rows.ToList();
        var page = qe.PageInfo?.PageNumber > 0 ? qe.PageInfo.PageNumber : 1;
        var size = qe.EntityName == "workflow" || qe.EntityName == "flowrun" ? PageSize : int.MaxValue;
        foreach (var r in all.Skip((page - 1) * size).Take(size))
        {
            var e = Retrieve(r.LogicalName, r.Id, null);
            // Like Dataverse: a distinct query leaves Entity.Id empty and returns only the columns asked for
            if (qe.Distinct)
            {
                var row = new Entity(r.LogicalName);
                foreach (var a in e.Attributes.Where(a => qe.ColumnSet.AllColumns || qe.ColumnSet.Columns.Contains(a.Key))) row[a.Key] = a.Value;
                if (qe.ColumnSet.Columns.Contains(r.LogicalName + "id")) row[r.LogicalName + "id"] = r.Id;
                e = row;
            }
            if (qe.EntityName == "solutioncomponent") AddLinkedSolution(qe, e);
            result.Entities.Add(e);
        }
        result.MoreRecords = all.Count > page * size;
        result.PagingCookie = "page" + page;
        return result;
    }

    public Guid Create(Entity entity) { throw new NotSupportedException(); }
    public void Delete(string entityName, Guid id) { throw new NotSupportedException(); }
    public OrganizationResponse Execute(OrganizationRequest request)
    {
        Requests.Add(request);
        if (request is AddSolutionComponentRequest add) return AddComponent(add);
        if (request is RemoveSolutionComponentRequest remove) return RemoveComponent(remove);

        var create = request as CreateRequest;
        if (create == null) throw new NotSupportedException();

        var target = create.Target;
        var error = FailCreate(target);
        if (error != null) { Log.Add("FAILED create"); throw error; }

        // Like Dataverse: a row of any table gets a new id when the request has none
        var id = target.Id == Guid.Empty ? Guid.NewGuid() : target.Id;
        var copy = new Entity(target.LogicalName, id);
        foreach (var a in target.Attributes) copy[a.Key] = a.Value;
        if (target.LogicalName == "workflow")
        {
            // Like Dataverse: a new flow is off, unmanaged and gets its own unique id
            copy["ismanaged"] = false;
            copy["statecode"] = new OptionSetValue(0);
            copy["statuscode"] = new OptionSetValue(1);
            copy["modifiedon"] = DateTime.UtcNow;
            copy["workflowidunique"] = Guid.NewGuid();
        }
        Records[id] = copy;
        if (create.Parameters.Contains("SolutionUniqueName"))
        {
            // Like Dataverse: the new row is a component of the solution it was created in
            var unique = (string)create.Parameters["SolutionUniqueName"];
            CreatedInSolution[id] = unique;
            var componentType = target.LogicalName == "connectionreference" ? ConnectionReferenceComponent
                : target.LogicalName == "environmentvariabledefinition" ? 380
                : FlowComponent;
            if (SolutionIds.TryGetValue(unique, out var solutionId)) Join(id, solutionId, componentType);
        }
        Log.Add("create");
        return new CreateResponse { Results = { ["id"] = id } };
    }

    /// <summary>Adds a component to a solution, like Dataverse: the component and the solution must exist</summary>
    private OrganizationResponse AddComponent(AddSolutionComponentRequest request)
    {
        var what = "addcomponent " + request.ComponentType + " " + request.SolutionUniqueName;
        var error = FailRequest(request);
        if (error != null) { Log.Add("FAILED " + what); throw error; }
        if (!Records.ContainsKey(request.ComponentId)) { Log.Add("FAILED " + what); throw new InvalidOperationException("The component doesn't exist."); }

        Join(request.ComponentId, SolutionIdOf(request.SolutionUniqueName), request.ComponentType);
        Log.Add(what);
        return new AddSolutionComponentResponse();
    }

    /// <summary>Removes a component from a solution only: the row of the component itself stays, like Dataverse</summary>
    private OrganizationResponse RemoveComponent(RemoveSolutionComponentRequest request)
    {
        var what = "removecomponent " + request.ComponentType + " " + request.SolutionUniqueName;
        var error = FailRequest(request);
        if (error != null) { Log.Add("FAILED " + what); throw error; }

        var membership = MembershipOf(request.ComponentId, SolutionIdOf(request.SolutionUniqueName), request.ComponentType);
        if (membership == null) { Log.Add("FAILED " + what); throw new InvalidOperationException("The component isn't in the solution."); }

        Records.Remove(membership.Id);
        Log.Add(what);
        return new RemoveSolutionComponentResponse();
    }

    /// <summary>The id of the solution with this unique name. Throws when there is none</summary>
    private Guid SolutionIdOf(string uniqueName)
    {
        if (!SolutionIds.TryGetValue(uniqueName, out var id)) throw new InvalidOperationException("The solution " + uniqueName + " doesn't exist.");
        return id;
    }

    /// <summary>A row of any table, with a new id and one column set. Returns the row, so a check can set more columns</summary>
    public Entity AddRow(string entity, string column, string value)
    {
        var e = new Entity(entity, Guid.NewGuid());
        e[column] = value;
        Records[e.Id] = e;
        return e;
    }

    /// <summary>A solution row, also registered by its unique name for the requests that name a solution</summary>
    public Guid AddSolution(string name, string uniqueName, bool managed = false, bool visible = true)
    {
        var e = new Entity("solution", Guid.NewGuid());
        e["friendlyname"] = name;
        e["uniquename"] = uniqueName;
        e["ismanaged"] = managed;
        e["isvisible"] = visible;
        Records[e.Id] = e;
        SolutionIds[uniqueName] = e.Id;
        return e.Id;
    }

    /// <summary>Makes a component a member of a solution: one solutioncomponent row. Does nothing when it already is</summary>
    public void Join(Guid componentId, Guid solutionId, int type = FlowComponent)
    {
        if (MembershipOf(componentId, solutionId, type) != null) return;

        var e = new Entity("solutioncomponent", Guid.NewGuid());
        e["objectid"] = componentId;
        e["componenttype"] = type;
        e["solutionid"] = solutionId;
        Records[e.Id] = e;
    }

    /// <summary>True when a component is a member of a solution</summary>
    public bool IsMember(Guid componentId, Guid solutionId, int type)
    {
        return MembershipOf(componentId, solutionId, type) != null;
    }

    /// <summary>The solutioncomponent row that links a component to a solution, or null</summary>
    private Entity MembershipOf(Guid componentId, Guid solutionId, int type)
    {
        return Records.Values.FirstOrDefault(c => c.LogicalName == "solutioncomponent"
            && c.GetAttributeValue<Guid>("objectid") == componentId
            && c.GetAttributeValue<Guid>("solutionid") == solutionId
            && c.GetAttributeValue<int>("componenttype") == type);
    }

    /// <summary>
    /// Adds the solution's columns to a solutioncomponent row as aliased values named solution.column, as a linked query returns them
    /// </summary>
    private void AddLinkedSolution(QueryExpression query, Entity row)
    {
        var link = query.LinkEntities.FirstOrDefault(l => l.LinkToEntityName == "solution");
        if (link == null) return;

        var solution = Records.Values.FirstOrDefault(s => s.LogicalName == "solution" && s.Id == row.GetAttributeValue<Guid>("solutionid"));
        if (solution == null) return;

        var alias = link.EntityAlias ?? "solution";
        row[alias + ".solutionid"] = new AliasedValue("solution", "solutionid", solution.Id);
        foreach (var a in solution.Attributes) row[alias + "." + a.Key] = new AliasedValue("solution", a.Key, a.Value);
    }
    public void Associate(string a, Guid b, Relationship c, EntityReferenceCollection d) { }
    public void Disassociate(string a, Guid b, Relationship c, EntityReferenceCollection d) { }

    public Guid AddRun(Guid flowId, string flowName, string status, DateTime startUtc, double? seconds, string errorCode = null, string errorMessage = null, string trigger = "Automated", long? durationMs = null)
    {
        var e = new Entity("flowrun", Guid.NewGuid());
        e["flowrunid"] = e.Id;
        e["name"] = "08584" + e.Id.ToString("N").Substring(0, 16).ToUpperInvariant() + "CU12";
        e["workflow"] = new EntityReference("workflow", flowId) { Name = flowName };
        e["workflowid"] = flowId.ToString();
        e["status"] = status;
        e["starttime"] = startUtc;
        if (seconds.HasValue) e["endtime"] = startUtc.AddSeconds(seconds.Value);
        if (durationMs.HasValue) e["duration"] = durationMs.Value;
        if (errorCode != null) e["errorcode"] = errorCode;
        if (errorMessage != null) e["errormessage"] = errorMessage;
        e["triggertype"] = trigger;
        Records[e.Id] = e;
        return e.Id;
    }

    public Guid AddConnectionReference(string logicalName, string displayName, string connectorId, string connectionId = null, bool managed = false)
    {
        var e = new Entity("connectionreference", Guid.NewGuid());
        e["connectionreferenceid"] = e.Id;
        e["connectionreferencelogicalname"] = logicalName;
        e["connectionreferencedisplayname"] = displayName;
        e["connectorid"] = connectorId;
        if (connectionId != null) e["connectionid"] = connectionId;
        e["ismanaged"] = managed;
        Records[e.Id] = e;
        return e.Id;
    }

    public Guid AddFlow(string name, string clientdata, bool on, bool managed = false, int category = 5)
    {
        var e = new Entity("workflow", Guid.NewGuid());
        e["name"] = name;
        e["clientdata"] = clientdata;
        e["category"] = new OptionSetValue(category);
        e["statecode"] = new OptionSetValue(on ? 1 : 0);
        e["statuscode"] = new OptionSetValue(on ? 2 : 1);
        e["ismanaged"] = managed;
        e["modifiedon"] = DateTime.UtcNow;
        e["workflowidunique"] = Guid.NewGuid();
        Records[e.Id] = e;
        return e.Id;
    }
}

static class FlowChecks
{
    static int failures;

    const string Valid = @"{""properties"":{""connectionReferences"":{""shared_commondataserviceforapps"":{""runtimeSource"":""embedded"",""connection"":{""connectionReferenceLogicalName"":""new_Dataverse""},""api"":{""name"":""shared_commondataserviceforapps""}}},""definition"":{""$schema"":""https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#"",""contentVersion"":""1.0.0.0"",""triggers"":{""Recurrence"":{""type"":""Recurrence"",""recurrence"":{""frequency"":""Day"",""interval"":1}}},""actions"":{""Today"":{""type"":""Compose"",""runAfter"":{},""inputs"":""@utcNow()""},""List_accounts"":{""type"":""OpenApiConnection"",""runAfter"":{""Today"":[""Succeeded""]},""inputs"":{""host"":{""connectionName"":""shared_commondataserviceforapps"",""operationId"":""ListRecords"",""apiId"":""/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps""},""parameters"":{""entityName"":""accounts""}}},""Check"":{""type"":""If"",""runAfter"":{""List_accounts"":[""Succeeded""]},""expression"":{""equals"":[1,1]},""actions"":{""Yes"":{""type"":""Compose"",""runAfter"":{},""inputs"":1}},""else"":{""actions"":{""No"":{""type"":""Compose"",""runAfter"":{},""inputs"":2}}}}}},""templateName"":""""},""schemaVersion"":""1.0.0.0""}";

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    static string Edit(string json, Action<Newtonsoft.Json.Linq.JObject> change)
    {
        var o = Newtonsoft.Json.Linq.JObject.Parse(json);
        change(o);
        return o.ToString();
    }

    [STAThread]
    static int Main(string[] args)
    {
        var shots = args.Length > 0 ? args[0] : null;
        // Every check keeps its settings in a file of its own, never in the user's XrmToolBox settings
        Settings.FileOverride = Path.Combine(Path.GetTempPath(), "fac-checks-settings-" + Guid.NewGuid().ToString("N") + ".xml");
        JsonChecks();
        LinksChecks();
        ExistingFileChecks();
        HelperChecks();
        ServiceChecks();
        CreateChecks();
        PrerequisiteChecks();
        RunChecks();
        UiChecks(shots);
        CreateUiChecks(shots);
        MembershipChecks(shots);
        ConnectionReferenceChecks(shots);
        Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }

    static void JsonChecks()
    {
        var formatted = FlowJson.Format(Valid);
        Check(formatted.Contains("\n  \"properties\": {"), "format indents with 2 spaces");
        Check(FlowJson.AreSame(Valid, formatted), "formatted and compact are the same flow");
        Check(FlowJson.AreSame(formatted.Replace("\n", "\r\n").Replace("  ", "    "), Valid), "indentation and line endings don't count");
        Check(!FlowJson.AreSame(Valid, Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "x")), "a changed value counts");
        Check(FlowJson.Compact(formatted) == Newtonsoft.Json.Linq.JToken.Parse(Valid).ToString(Newtonsoft.Json.Formatting.None), "compact gives one line");
        Check(FlowJson.Format("not json") == "not json", "format leaves non-JSON as is");

        var ok = FlowJson.Check(formatted);
        Check(ok.IsValid && ok.Warnings.Count == 0, "valid flow passes the checks: " + ok);

        var bad = FlowJson.Check(formatted.Replace("\"Today\": {", "\"Today\" {"));
        Check(!bad.IsValid && bad.Errors[0].StartsWith("Not valid JSON"), "syntax error reported: " + bad.Errors.FirstOrDefault());

        var renamed = FlowJson.Check(Edit(Valid, o => { var a = (Newtonsoft.Json.Linq.JObject)o["properties"]["definition"]["actions"]; var t = a["Today"]; a.Remove("Today"); a["Now"] = t; }));
        Check(renamed.Errors.Any(e => e.Contains("\"List_accounts\" runs after \"Today\"")), "renamed action caught by runAfter: " + renamed);

        var nested = FlowJson.Check(Edit(Valid, o => o["properties"]["definition"]["actions"]["Check"]["else"]["actions"]["No"]["runAfter"] = Newtonsoft.Json.Linq.JObject.Parse("{\"Missing\":[\"Succeeded\"]}")));
        Check(nested.Errors.Any(e => e.Contains("Check (else) > No")), "runAfter checked inside the else branch: " + nested);

        var connection = FlowJson.Check(Edit(Valid, o => ((Newtonsoft.Json.Linq.JObject)o["properties"]["connectionReferences"]).RemoveAll()));
        Check(connection.Errors.Any(e => e.Contains("shared_commondataserviceforapps")), "undeclared connection caught: " + connection);

        var noTrigger = FlowJson.Check(Edit(Valid, o => o["properties"]["definition"]["triggers"] = new Newtonsoft.Json.Linq.JObject()));
        Check(!noTrigger.IsValid, "flow without trigger refused");

        var twoTriggers = FlowJson.Check(Edit(Valid, o => o["properties"]["definition"]["triggers"]["Second"] = Newtonsoft.Json.Linq.JObject.Parse("{\"type\":\"Request\"}")));
        Check(twoTriggers.IsValid && twoTriggers.Warnings.Count == 1, "two triggers is a warning only");

        Check(!FlowJson.Check("[1,2]").IsValid && !FlowJson.Check("{}").IsValid, "array and empty object refused");
    }

    static void LinksChecks()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fac-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var links = FlowLinks.Load(folder);
        Check(links.Links.Count == 0, "no links file yet: empty");

        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var pa = links.GetOrAddPath(a, "Sync accounts: nightly / v2");
        var pb = links.GetOrAddPath(b, "Sync accounts: nightly / v2");
        var pc = links.GetOrAddPath(c, "../../../etc/passwd");
        Check(Path.GetFileName(pa) == "Sync accounts_ nightly _ v2.json", "file named after the flow: " + Path.GetFileName(pa));
        Check(pb != pa && Path.GetFileName(pb).Contains(b.ToString("N").Substring(0, 8)), "same name gets the id: " + Path.GetFileName(pb));
        Check(PathSafety.IsInside(pc, folder), "dangerous name stays in the folder: " + pc);
        Check(links.GetOrAddPath(a, "Renamed flow") == pa, "existing link kept when the flow is renamed");
        links.Save();

        var again = FlowLinks.Load(folder);
        Check(again.GetPath(a) == pa && again.GetPath(b) == pb && again.Links.Count == 3, "links file round trip");
        var text = File.ReadAllText(Path.Combine(folder, FlowLinks.FileName));
        Check(!text.Contains(folder), "links file holds relative paths only");

        File.WriteAllText(Path.Combine(folder, FlowLinks.FileName),
            "{\"flows\":[{\"id\":\"" + a + "\",\"file\":\"../outside.json\"},{\"id\":\"" + b + "\",\"file\":" + Newtonsoft.Json.JsonConvert.ToString(Path.Combine(Path.GetTempPath(), "x.json")) + "},{\"$type\":\"System.IO.FileInfo, mscorlib\",\"id\":\"" + c + "\",\"file\":\"ok.json\"}]}");
        var hostile = FlowLinks.Load(folder);
        Check(hostile.GetPath(a) == null && hostile.GetPath(b) == null, "paths leaving the folder ignored");
        Check(hostile.GetPath(c) == Path.Combine(folder, "ok.json"), "$type ignored, plain entry read");

        File.WriteAllText(Path.Combine(folder, FlowLinks.FileName), "{ not json");
        try
        {
            FlowLinks.Load(folder);
            Check(false, "broken links file reported");
        }
        catch (InvalidDataException)
        {
            Check(true, "broken links file reported");
        }
    }

    static void ExistingFileChecks()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fac-existing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "ActingSync"));
        Directory.CreateDirectory(Path.Combine(folder, "node_modules", "x"));
        Directory.CreateDirectory(Path.Combine(folder, "Other"));

        var other = Edit(Valid, o => o["properties"]["definition"]["triggers"] = Newtonsoft.Json.Linq.JObject.Parse("{\"manual\":{\"type\":\"Request\"}}"));
        var acting = new CloudFlow { Id = Guid.NewGuid(), Name = "Sample Acting sync", OrganizationContent = Valid };
        var exact = new CloudFlow { Id = Guid.NewGuid(), Name = "Manual one", OrganizationContent = other };
        var none = new CloudFlow { Id = Guid.NewGuid(), Name = "No file", OrganizationContent = Edit(Valid, o => o["properties"]["definition"]["actions"] = Newtonsoft.Json.Linq.JObject.Parse("{\"Only\":{\"type\":\"Compose\"}}")) };

        // The repo's own file: same trigger and actions, edited since (like a flow.json built by scripts)
        var flowJson = Path.Combine(folder, "ActingSync", "flow.json");
        File.WriteAllText(flowJson, FlowJson.Format(Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "edited in the repo")));
        var otherJson = Path.Combine(folder, "Other", "manual.json");
        File.WriteAllText(otherJson, FlowJson.Format(other));
        File.WriteAllText(Path.Combine(folder, "node_modules", "x", "copy.json"), Valid);
        File.WriteAllText(Path.Combine(folder, "package.json"), "{\"name\":\"x\"}");

        var links = FlowLinks.Load(folder);
        var matches = FlowFileMatcher.Find(new[] { acting, exact, none }, links);
        Check(matches.Count == 2, "two flows found in existing files: " + string.Join(", ", matches.Select(m => m.Flow.Name + "=" + Path.GetFileName(m.Path))));
        Check(matches.Any(m => m.Flow == acting && m.Path == flowJson && !m.Same), "edited flow.json matched by trigger and action names");
        Check(matches.Any(m => m.Flow == exact && m.Path == otherJson && m.Same), "exact copy matched");
        Check(matches.All(m => !m.Path.Contains("node_modules")), "node_modules ignored");

        // A second look-alike makes it ambiguous: picked by hand instead
        File.WriteAllText(Path.Combine(folder, "ActingSync", "flow-old.json"), FlowJson.Format(Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "older")));
        matches = FlowFileMatcher.Find(new[] { acting, exact }, links);
        Check(matches.Count == 1 && matches[0].Flow == exact, "ambiguous look-alikes left to the user");

        Check(links.SetPath(acting.Id, acting.Name, flowJson), "link to an existing file inside the folder");
        Check(links.GetPath(acting.Id) == flowJson, "linked path resolved");
        Check(!links.SetPath(exact.Id, exact.Name, Path.Combine(Path.GetTempPath(), "elsewhere.json")), "file outside the folder refused");
        Check(!links.SetPath(exact.Id, exact.Name, Path.Combine(folder, FlowLinks.FileName)), "the links file itself refused");
        links.Save();
        Check(File.ReadAllText(links.LinksFilePath).Contains("\"ActingSync/flow.json\""), "stored relative with forward slashes");
        Check(FlowLinks.Load(folder).GetPath(acting.Id) == flowJson, "existing-file link survives a reload");

        matches = FlowFileMatcher.Find(new[] { acting, exact }, links);
        Check(matches.All(m => m.Flow != acting && m.Path != flowJson), "linked flows and files not offered again");

        acting.LocalPath = flowJson;
        acting.LocalContent = File.ReadAllText(flowJson);
        Check(acting.State == LocalState.Changed, "own file that differs shows as changed, ready to push");

        links.Remove(acting.Id);
        Check(links.GetPath(acting.Id) == null && File.Exists(flowJson), "unlink keeps the file");
    }

    static void HelperChecks()
    {
        var settings = new Settings();
        var dev = "https://contoso-dev.crm.dynamics.com/";
        var test = "https://contoso-test.crm.dynamics.com";
        var a = new FlowSolution { Id = Guid.NewGuid(), Name = "Acting", UniqueName = "acting" };
        var b = new FlowSolution { Id = Guid.NewGuid(), Name = "Core", UniqueName = "core" };
        settings.AddRecentSolution(dev, a);
        settings.AddRecentSolution(dev, b);
        settings.AddRecentSolution(dev.ToUpperInvariant(), a);
        settings.AddRecentSolution(test, b);
        var recent = settings.GetRecentSolutions("https://contoso-dev.crm.dynamics.com");
        Check(recent.Count == 2 && recent[0].Id == a.Id && recent[1].Id == b.Id, "recent solutions: latest first, no duplicates, address case and slash ignored");
        Check(settings.GetRecentSolutions(test).Single().Id == b.Id, "recent solutions kept per environment");
        for (var i = 0; i < 12; i++) settings.AddRecentSolution(dev, new FlowSolution { Id = Guid.NewGuid(), Name = "S" + i });
        Check(settings.GetRecentSolutions(dev).Count == 8 && settings.GetRecentSolutions(test).Count == 1, "at most 8 per environment");
        Check(settings.ReopenLastSolution, "reopen last solution on by default");

        // Saved to the checks' own file and read back from it, never to XrmToolBox's settings
        settings.RunsFailedFirst = true;
        settings.Save();
        var reloaded = Settings.Load();
        Check(reloaded.RunsFailedFirst && reloaded.GetRecentSolutions(dev).Count == 8, "settings saved and read back from the checks' own file");
        File.Delete(Settings.FileOverride);

        var folder = Path.Combine(Path.GetTempPath(), "fac-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var links = FlowLinks.Load(folder);
        links.GetOrAddPath(Guid.NewGuid(), "One");
        links.Save();
        Check(!File.ReadAllText(links.LinksFilePath).Contains("buildCommand"), "no buildCommand written when there is none");
        links.BuildCommand = "python flows/build-all.py";
        links.Save();
        Check(FlowLinks.Load(folder).BuildCommand == "python flows/build-all.py", "buildCommand kept in the links file");

        var ok = BuildRunner.Run("echo built > out.txt && echo done", folder);
        Check(ok.Succeeded && ok.Output.Contains("done") && File.Exists(Path.Combine(folder, "out.txt")), "build runs in its folder and captures output");
        // BuildRunner runs cmd.exe on Windows, where ';' is plain text, and /bin/sh elsewhere: same test of the failing exit code
        var failCommand = Environment.OSVersion.Platform == PlatformID.Win32NT ? "echo broken 1>&2 & exit /b 3" : "echo broken 1>&2; exit 3";
        var failed = BuildRunner.Run(failCommand, folder);
        Check(!failed.Succeeded && failed.ExitCode == 3 && failed.Output.Contains("broken"), "failed build reported with its error output");
    }

    static void ServiceChecks()
    {
        var fake = new FakeService { PageSize = 2 };
        var solution = Guid.NewGuid();
        var on = fake.AddFlow("B on", Valid, true);
        var off = fake.AddFlow("A off", Valid, false);
        var managed = fake.AddFlow("C managed", Valid, true, true);
        fake.AddFlow("Classic workflow", "<xml/>", true, false, 0);
        fake.AddFlow("D", Valid, false);
        fake.Join(on, solution);
        fake.Join(managed, solution);
        var service = new FlowService(fake);

        var all = service.GetFlows(null);
        Check(all.Count == 4 && all.All(f => f.Name != "Classic workflow"), "only cloud flows, over several pages: " + all.Count);
        var inSolution = service.GetFlows(solution);
        Check(inSolution.Select(f => f.Name).OrderBy(n => n).SequenceEqual(new[] { "B on", "C managed" }), "flows of one solution");
        Check(all.Single(f => f.Id == on).IsOn && !all.Single(f => f.Id == off).IsOn, "on and off read from statecode");

        var edited = Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "edited");

        fake.Log.Clear();
        var r1 = service.Push(on, edited);
        Check(string.Join(",", fake.Log) == "state=0,clientdata,state=1", "flow that is on: off, update, on (" + string.Join(",", fake.Log) + ")");
        Check(r1.Updated && !r1.LeftOff && r1.WasOn && FlowJson.AreSame((string)fake.Records[on]["clientdata"], edited), "definition updated, flow on again");
        Check(!((string)fake.Records[on]["clientdata"]).Contains("\n"), "stored on one line");
        Check(((OptionSetValue)fake.Records[on]["statuscode"]).Value == 2, "status back to activated");

        fake.Log.Clear();
        var r2 = service.Push(off, edited);
        Check(string.Join(",", fake.Log) == "clientdata" && r2.Updated, "flow that is off: update only, stays off");

        fake.Log.Clear();
        var r3 = service.Push(managed, edited);
        Check(!r3.Updated && fake.Log.Count == 0 && r3.Message.Contains("managed"), "managed flow refused, nothing changed");

        fake.Log.Clear();
        fake.FailUpdate = e => e.Contains("clientdata") ? new InvalidOperationException("Flow definition invalid") : null;
        var r4 = service.Push(on, Valid);
        Check(string.Join(",", fake.Log) == "state=0,FAILED clientdata,state=1", "refused update: turned back on (" + string.Join(",", fake.Log) + ")");
        Check(!r4.Updated && !r4.LeftOff && r4.Message.Contains("Flow definition invalid") && r4.Message.Contains("turned back on"), "refused update reported: " + r4.Message);

        fake.Log.Clear();
        fake.FailUpdate = e => e.Contains("statecode") && e.GetAttributeValue<OptionSetValue>("statecode").Value == 1 ? new InvalidOperationException("Connection not authorized") : null;
        var r5 = service.Push(on, Valid);
        Check(r5.Updated && r5.LeftOff && r5.Message.Contains("OFF") && r5.Message.Contains("Connection not authorized"), "flow left off reported: " + r5.Message);
        Check(((OptionSetValue)fake.Records[on]["statecode"]).Value == 0, "really off on the organization");

        fake.Log.Clear();
        fake.FailUpdate = e => e.Contains("statecode") ? new InvalidOperationException("No privilege") : null;
        fake.Records[on]["statecode"] = new OptionSetValue(1);
        var r6 = service.Push(on, edited);
        Check(!r6.Updated && !r6.LeftOff && fake.Log.SequenceEqual(new[] { "FAILED state=0" }), "can't turn off: nothing updated");

        fake.FailUpdate = e => null;
        var r7 = service.Push(off, "{ broken");
        Check(!r7.Updated && r7.Message.Contains("valid JSON"), "invalid JSON never sent");

        // Turning several flows on: one fails, the others still go, the one already on is left alone
        var bulk = new FakeService();
        var b1 = bulk.AddFlow("Bulk 1", Valid, false);
        var b2 = bulk.AddFlow("Bulk 2 broken", Valid, false);
        var b3 = bulk.AddFlow("Bulk 3", Valid, false);
        var b4 = bulk.AddFlow("Bulk 4 already on", Valid, true);
        const string powerAutomateError = "Flow client error returned with status code \"BadRequest\" and details \"{\"error\":{\"code\":\"InvalidOpenApiFlow\",\"message\":\"Flow save failed with code 'InvalidRequestContent' and message 'The 'id' property '.../connections/' is not valid.'.\"}}\".";
        bulk.FailUpdate = e => e.Id == b2 ? new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060467), Message = powerAutomateError }, powerAutomateError) : null;
        var progress = new List<string>();
        var states = new FlowService(bulk).SetStates(new FlowService(bulk).GetFlows(null), true, progress.Add);
        Check(states.Count == 4 && states.Count(s => s.Changed) == 2, "bulk turn on: two turned on, one failed, one already on");
        Check(((OptionSetValue)bulk.Records[b1]["statecode"]).Value == 1 && ((OptionSetValue)bulk.Records[b3]["statecode"]).Value == 1, "flow after the failure still turned on");
        Check(((OptionSetValue)bulk.Records[b2]["statecode"]).Value == 0 && states.Single(s => s.FlowId == b2).Error != null, "failed flow stays off, error kept");
        Check(!states.Single(s => s.FlowId == b4).Changed && bulk.Log.Count == 3, "flow already on not updated: " + string.Join(",", bulk.Log));
        Check(progress.Count == 3, "progress for each flow changed: " + progress.Count);

        var codes = ErrorReport.Codes(states.Single(s => s.FlowId == b2).Error);
        Check(codes.SequenceEqual(new[] { "0x80060467", "BadRequest", "InvalidOpenApiFlow", "InvalidRequestContent" }), "error codes found: " + string.Join(", ", codes));
        var stateText = ErrorReport.ForStates(states, "dev (https://dev.crm3.dynamics.com/)", new DateTime(2026, 10, 22, 9, 30, 0));
        Check(stateText.StartsWith("Turn on: 2 done, 1 failed, 1 unchanged"), "bulk summary line: " + stateText.Split('\n')[0]);
        Check(stateText.IndexOf("FAILED Bulk 2 broken") < stateText.IndexOf("OK     Bulk 1"), "failures listed first");
        Check(stateText.Contains("Codes: 0x80060467, BadRequest, InvalidOpenApiFlow, InvalidRequestContent") && stateText.Contains(b2.ToString()), "failure has its codes and flow id");
        var single = ErrorReport.Build("The flows couldn't be read", new InvalidOperationException("outer", new InvalidOperationException(powerAutomateError)), "dev", new DateTime(2026, 10, 22, 9, 30, 0));
        Check(single.Contains("Codes:       BadRequest, InvalidOpenApiFlow, InvalidRequestContent") && single.Contains("Environment: dev") && single.Contains("<- InvalidOperationException"), "error text has codes, environment and inner errors");
        Check(ErrorReport.Codes(new InvalidOperationException("plain")).Count == 0, "no codes in a plain message");
    }

    static void CreateChecks()
    {
        var names = FlowCreator.ConnectionReferenceNames(Valid);
        Check(names.SequenceEqual(new[] { "new_Dataverse" }), "connection references read from the file: " + string.Join(",", names));
        var withVariable = Edit(Valid, o => o["properties"]["definition"]["parameters"] = Newtonsoft.Json.Linq.JObject.Parse("{\"Mailbox (new_Mailbox)\":{\"type\":\"String\",\"defaultValue\":\"x\",\"metadata\":{\"schemaName\":\"new_Mailbox\"}}}"));
        Check(FlowCreator.EnvironmentVariableNames(withVariable).SequenceEqual(new[] { "new_Mailbox" }), "environment variables read from the file");
        Check(FlowCreator.ConnectionReferenceNames("not json").Count == 0 && FlowCreator.EnvironmentVariableNames("not json").Count == 0, "names of a file that isn't JSON: none, no error");

        var empty = new FakeService();
        var creator = new FlowCreator(empty);
        Check(creator.Missing(Valid).SequenceEqual(new[] { "connection reference new_Dataverse" }), "missing connection reference reported");
        empty.AddRow("connectionreference", "connectionreferencelogicalname", "new_dataverse");
        Check(creator.Missing(Valid).Count == 0, "connection reference found whatever its case");

        var noReference = new FakeService();
        var refused = new FlowCreator(noReference).Create(Guid.NewGuid(), "Needs a reference", "", Valid, "MySolution");
        Check(!refused.Created && refused.Message.Contains("new_Dataverse") && noReference.Records.Count == 0 && noReference.Log.Count == 0,
            "create stops on a missing connection reference: " + refused.Message);

        var fake = new FakeService();
        fake.AddRow("connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        var flowCreator = new FlowCreator(fake);
        var newId = Guid.NewGuid();
        var progress = new List<string>();
        var created = flowCreator.Create(newId, "Created flow", "Made by a check", FlowJson.Format(Valid), "MySolution", progress.Add);
        Check(created.Created && created.FlowId == newId && created.PushedContent == FlowJson.Compact(Valid), "flow created: " + created.Message);
        var record = fake.Records[newId];
        Check(record.GetAttributeValue<Guid>("workflowid") == newId && record.GetAttributeValue<string>("name") == "Created flow"
            && record.GetAttributeValue<string>("description") == "Made by a check", "created record has id, name and description");
        Check(record.GetAttributeValue<OptionSetValue>("category").Value == 5 && record.GetAttributeValue<OptionSetValue>("type").Value == 1
            && record.GetAttributeValue<string>("primaryentity") == "none", "created record is a cloud flow of no table");
        var stored = record.GetAttributeValue<string>("clientdata");
        Check(stored == FlowJson.Compact(Valid) && !stored.Contains("\n"), "definition stored on one line");
        Check(fake.CreatedInSolution.ContainsKey(newId) && fake.CreatedInSolution[newId] == "MySolution", "created in the solution asked for");
        Check(string.Join(",", fake.Log) == "create", "one create and nothing else: " + string.Join(",", fake.Log));
        Check(progress.Count == 2, "progress reported while creating: " + progress.Count);
        var listed = new FlowService(fake).GetFlows(null).SingleOrDefault(f => f.Id == newId);
        Check(listed != null && !listed.IsOn, "created flow listed, and off");

        var again = flowCreator.Create(newId, "Created flow again", "", Valid, "MySolution");
        Check(!again.Created && again.Message.Contains("already exists") && fake.Log.Count == 1, "same id again: refused, no second create");

        var notJson = flowCreator.Create(Guid.NewGuid(), "Broken", "", "not json", "MySolution");
        Check(!notJson.Created && notJson.Message.StartsWith("The file isn't valid JSON"), "invalid JSON refused: " + notJson.Message);

        var noSolution = flowCreator.Create(Guid.NewGuid(), "No solution", "", Valid, "");
        Check(!noSolution.Created && noSolution.Message.Contains("Pick a solution") && fake.Log.Count == 1, "no solution: refused: " + noSolution.Message);

        var failing = new FakeService();
        failing.AddRow("connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        failing.FailCreate = e => new InvalidOperationException("Privilege missing");
        var denied = new FlowCreator(failing).Create(Guid.NewGuid(), "Denied", "", Valid, "MySolution");
        Check(!denied.Created && denied.Message.Contains("Privilege missing") && failing.Log.SequenceEqual(new[] { "FAILED create" }), "Dataverse refusal reported: " + denied.Message);

        var folder = Path.Combine(Path.GetTempPath(), "fac-create-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var linkId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, FlowLinks.FileName), "{\"flows\":[{\"id\":\"" + linkId + "\",\"file\":\"Described.json\",\"name\":\"Described\",\"description\":\"d\"}]}");
        var links = FlowLinks.Load(folder);
        File.WriteAllText(Path.Combine(folder, "Described.json"), Valid);
        Check(links.SetPath(linkId, "Described", Path.Combine(folder, "Described.json")), "link replaced");
        links.Save();
        Check(FlowLinks.Load(folder).Links.Single(l => l.Id == linkId).Description == "d", "description kept when the link is replaced");
    }

    /// <summary>The flow definition of Valid, with these parameters (a JSON object text)</summary>
    static string WithParameters(string parameters)
    {
        return Edit(Valid, o => o["properties"]["definition"]["parameters"] = Newtonsoft.Json.Linq.JObject.Parse(parameters));
    }

    /// <summary>The first row of a table whose text column holds the value, or null</summary>
    static Entity RowOf(FakeService fake, string entityName, string column, string value)
    {
        return fake.Records.Values.FirstOrDefault(r => r.LogicalName == entityName && string.Equals(r.GetAttributeValue<string>(column), value, StringComparison.OrdinalIgnoreCase));
    }

    static void PrerequisiteChecks()
    {
        var parameters = "{\"Mailbox (new_Mailbox)\":{\"type\":\"String\",\"defaultValue\":\"a@b\",\"metadata\":{\"schemaName\":\"new_Mailbox\",\"description\":\"d\"}},"
            + "\"Flag (new_Flag)\":{\"type\":\"Bool\",\"defaultValue\":true,\"metadata\":{\"schemaName\":\"new_Flag\"}}}";
        var definition = WithParameters(parameters);

        var variables = FlowCreator.Variables(definition);
        Check(variables.Count == 2 && variables[0].DisplayName == "Mailbox" && variables[1].DisplayName == "Flag", "variables read with their display names");
        Check(variables[0].SchemaName == "new_Mailbox" && variables[0].FlowType == "String" && variables[0].Description == "d" && (string)variables[0].DefaultValue == "a@b",
            "variable type, default and description read");
        Check(variables[1].FlowType == "Bool" && (bool)variables[1].DefaultValue && variables[1].Description == "", "boolean variable read, without description");
        Check(FlowCreator.Variables(Valid).Count == 0 && FlowCreator.Variables("not json").Count == 0, "no variables without parameters, or in a file that isn't JSON");
        var references = FlowCreator.References(Valid);
        Check(references.Count == 1 && references[0].LogicalName == "new_Dataverse" && references[0].ApiName == "shared_commondataserviceforapps", "connection reference read with its connector");

        var fake = new FakeService();
        var creator = new FlowCreator(fake);
        var progress = new List<string>();
        var lines = creator.CreatePrerequisites(definition, "MySolution", progress.Add);
        Check(lines.Count == 3 && lines[0] == "Created environment variable new_Mailbox." && lines[1] == "Created environment variable new_Flag."
            && lines[2].StartsWith("Created connection reference new_Dataverse: pick its connection in the solution before turning the flow on."),
            "prerequisites created, variables first: " + string.Join(" | ", lines));
        var mailbox = RowOf(fake, "environmentvariabledefinition", "schemaname", "new_Mailbox");
        Check(mailbox != null && mailbox.GetAttributeValue<OptionSetValue>("type").Value == 100000000 && mailbox.GetAttributeValue<string>("defaultvalue") == "a@b"
            && mailbox.GetAttributeValue<string>("description") == "d" && mailbox.GetAttributeValue<string>("displayname") == "Mailbox",
            "string variable created with type, default, description and display name");
        var flag = RowOf(fake, "environmentvariabledefinition", "schemaname", "new_Flag");
        Check(flag != null && flag.GetAttributeValue<OptionSetValue>("type").Value == 100000002 && flag.GetAttributeValue<string>("defaultvalue") == "yes", "boolean variable created with the default yes");
        var reference = RowOf(fake, "connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        Check(reference != null && reference.GetAttributeValue<string>("connectorid") == "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps" && !reference.Contains("connectionid"),
            "connection reference created with its connector and no connection");
        Check(progress.Count == 3, "progress reported for each item: " + progress.Count);
        Check(fake.CreatedInSolution.Count == 3 && fake.CreatedInSolution.Values.All(v => v == "MySolution"), "every prerequisite created in the solution asked for");
        Check(creator.Missing(definition).Count == 0, "nothing missing after the prerequisites");
        var prerequisitesFlow = creator.Create(Guid.NewGuid(), "Prerequisites flow", "", definition, "MySolution");
        Check(prerequisitesFlow.Created, "the flow is created once its prerequisites exist: " + prerequisitesFlow.Message);
        var again = creator.CreatePrerequisites(definition, "MySolution");
        Check(again.Count == 0 && fake.CreatedInSolution.Count == 4, "nothing created again on a second run");

        var existing = new FakeService();
        existing.AddRow("environmentvariabledefinition", "schemaname", "new_Mailbox");
        var existingLines = new FlowCreator(existing).CreatePrerequisites(definition, "MySolution");
        Check(existingLines.Count == 2 && existingLines.All(l => !l.Contains("new_Mailbox")) && existing.Log.Count(l => l == "create") == 2,
            "a variable that exists is not created again: " + string.Join(" | ", existingLines));

        var empty = new FakeService();
        new FlowCreator(empty).CreatePrerequisites(WithParameters("{\"Empty (new_Empty)\":{\"type\":\"String\",\"defaultValue\":\"\",\"metadata\":{\"schemaName\":\"new_Empty\"}},"
            + "\"Nothing (new_Nothing)\":{\"type\":\"String\",\"defaultValue\":null,\"metadata\":{\"schemaName\":\"new_Nothing\"}}}"), "MySolution");
        var emptyRow = RowOf(empty, "environmentvariabledefinition", "schemaname", "new_Empty");
        var nothingRow = RowOf(empty, "environmentvariabledefinition", "schemaname", "new_Nothing");
        Check(emptyRow != null && nothingRow != null && !emptyRow.Contains("defaultvalue") && !nothingRow.Contains("defaultvalue"), "an empty or null default leaves defaultvalue unset");

        var odd = new FakeService();
        var oddLines = new FlowCreator(odd).CreatePrerequisites(WithParameters("{\"Odd (new_Odd)\":{\"type\":\"Image\",\"metadata\":{\"schemaName\":\"new_Odd\"}}}"), "MySolution");
        Check(oddLines.Contains("new_Odd has the type Image, which can't be created here.") && RowOf(odd, "environmentvariabledefinition", "schemaname", "new_Odd") == null && oddLines.Count == 2,
            "a type that can't be created is reported and nothing is created for it: " + string.Join(" | ", oddLines));

        var refused = new FakeService();
        refused.FailCreate = e => e.LogicalName == "environmentvariabledefinition" ? new InvalidOperationException("Privilege missing") : null;
        List<string> refusedLines = null;
        var threw = false;
        try
        {
            refusedLines = new FlowCreator(refused).CreatePrerequisites(definition, "MySolution");
        }
        catch (Exception)
        {
            threw = true;
        }
        Check(!threw && refusedLines.Contains("new_Mailbox couldn't be created: Privilege missing") && refusedLines.Any(l => l.StartsWith("Created connection reference new_Dataverse")),
            "a refused variable is reported, without a throw, and the others are still created");
    }

    static void RunChecks()
    {
        var now = new DateTime(2026, 10, 14, 12, 0, 0, DateTimeKind.Utc);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var query = FlowRunService.BuildQuery(new[] { a, b }, 7, false, now);
        var columns = query.ColumnSet.Columns;
        Check(query.EntityName == "flowrun" && new[] { "name", "workflow", "status", "starttime", "endtime", "duration", "errorcode", "errormessage", "triggertype", "flowrunid" }.All(columns.Contains),
            "run query reads flowrun with its logical column names: " + string.Join(",", columns));
        var workflow = query.Criteria.Conditions.Single(c => c.AttributeName == "workflow");
        Check(workflow.Operator == ConditionOperator.In && workflow.Values.Cast<Guid>().SequenceEqual(new[] { a, b }), "run query limited to the flows listed");
        var start = query.Criteria.Conditions.Single(c => c.AttributeName == "starttime");
        Check(start.Operator == ConditionOperator.GreaterEqual && (DateTime)start.Values[0] == now.AddDays(-7), "run query limited to the last 7 days");
        Check(query.Criteria.Conditions.All(c => c.AttributeName != "status"), "all runs: no status filter");
        Check(query.Orders.Single().AttributeName == "starttime" && query.Orders.Single().OrderType == OrderType.Descending, "newest runs first");
        var failedQuery = FlowRunService.BuildQuery(new[] { a }, 3, true, now);
        var status = failedQuery.Criteria.Conditions.Single(c => c.AttributeName == "status");
        Check(status.Operator == ConditionOperator.Equal && (string)status.Values[0] == "Failed", "failed only: status = Failed");

        var fake = new FakeService { PageSize = 2 };
        var sync = fake.AddFlow("Account sync", Valid, true);
        var notify = fake.AddFlow("Notify owner", Valid, true);
        var other = fake.AddFlow("Not in the solution", Valid, true);
        fake.AddRun(sync, "Account sync", "Success", now.AddHours(-1), 12.4);
        var failedRun = fake.AddRun(sync, "Account sync", "Failed", now.AddHours(-3), 3.2, "ActionFailed", "An action failed. No dependent actions succeeded.\nList_accounts: 403 Forbidden", "Scheduled");
        fake.AddRun(notify, "Notify owner", "Cancelled", now.AddDays(-2), null, null, null, "Automated", 185000);
        fake.AddRun(notify, "Notify owner", "Success", now.AddDays(-8), 1);
        fake.AddRun(other, "Not in the solution", "Failed", now.AddHours(-2), 1, "X", "Y");

        var flows = new FlowService(fake).GetFlows(null).Where(f => f.Id != other).ToList();
        var service = new FlowRunService(fake);
        fake.Queries.Clear();
        var result = service.GetRuns(flows, 7, false, now);
        Check(result.Runs.Count == 3 && !result.Unavailable && result.Message == null, "runs of the last 7 days of the listed flows, over several pages: " + result.Runs.Count);
        Check(fake.Queries.Count == 2 && fake.Queries.All(q => q.EntityName == "flowrun"), "second page read with the paging cookie: " + fake.Queries.Count);
        Check(result.Runs.Select(r => r.Status).SequenceEqual(new[] { "Success", "Failed", "Cancelled" }), "newest first: " + string.Join(",", result.Runs.Select(r => r.Status)));
        var failed = result.Runs.Single(r => r.Id == failedRun);
        Check(failed.FlowName == "Account sync" && failed.FlowId == sync && failed.FlowUniqueId == flows.Single(f => f.Id == sync).UniqueId, "run linked to its flow, with the flow's unique id");
        Check(failed.IsFailed && failed.ErrorCode == "ActionFailed" && failed.ErrorMessage.Contains("403 Forbidden") && failed.TriggerType == "Scheduled", "error code, message and trigger mapped");
        Check(failed.Duration == TimeSpan.FromSeconds(3.2) && failed.DurationText == "3.2 s", "duration from start and end: " + failed.DurationText);
        var cancelled = result.Runs.Single(r => r.Status == "Cancelled");
        Check(cancelled.Duration == TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(5) && cancelled.DurationText == "3 min 05 s", "duration from milliseconds when there is no end: " + cancelled.DurationText);
        Check(failed.RunName.StartsWith("08584") && failed.StartTime == now.AddHours(-3), "run id and start mapped");

        var onlyFailed = service.GetRuns(flows, 7, true, now);
        Check(onlyFailed.Runs.Count == 1 && onlyFailed.Runs[0].Id == failedRun, "failed only");
        var longer = service.GetRuns(flows, 10, false, now);
        Check(longer.Runs.Count == 4, "more days, more runs");
        var sorted = FlowRunService.Sort(result.Runs, true);
        Check(sorted[0].IsFailed && sorted[1].Status == "Success", "failed first, then newest");

        var none = service.GetRuns(flows.Where(f => f.Id == notify).ToList(), 1, false, now);
        Check(none.Runs.Count == 0 && !none.Unavailable && none.Message.Contains("No runs in the last 1 day(s)") && none.Message.Contains("may be off"), "zero runs explained: " + none.Message);
        Check(service.GetRuns(new List<CloudFlow>(), 7, false, now).Message.Contains("Load the flows"), "no flows loaded: asks to load them");

        // 150 flows: the In condition is split
        var many = Enumerable.Range(0, 150).Select(i => new CloudFlow { Id = Guid.NewGuid(), Name = "F" + i }).ToList();
        many.Add(flows.Single(f => f.Id == sync));
        fake.Queries.Clear();
        var chunked = service.GetRuns(many, 7, false, now);
        Check(fake.Queries.Count >= 2 && fake.Queries.All(q => q.Criteria.Conditions[0].Values.Count <= FlowRunService.FlowsPerQuery) && chunked.Runs.Count == 2, "many flows: queries of 100 flows at most");

        fake.FailQuery = q => q.EntityName == "flowrun"
            ? new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80041102), Message = "The entity with a name = 'flowrun' with namemapping = 'Logical' was not found in the MetadataCache." })
            : null;
        var missing = service.GetRuns(flows, 7, false, now);
        Check(missing.Unavailable && missing.Runs.Count == 0 && missing.Message.Contains("run history in Dataverse may be off") && missing.Message.Contains("read access on the Flow Run table"), "missing table: clear message: " + missing.Message);

        fake.FailQuery = q => new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Principal user (Id=...) is missing prvReadflowrun privilege" });
        Check(service.GetRuns(flows, 7, false, now).Unavailable, "no read privilege on Flow Run: same clear message");

        // Other errors are not rethrown: GetRuns puts them in the result, and the Runs tab shows them with their details
        fake.FailQuery = q => new TimeoutException("The request channel timed out");
        var timedOut = service.GetRuns(flows, 7, false, now);
        Check(timedOut.Error == "The request channel timed out" && !timedOut.Unavailable && timedOut.Runs.Count == 0, "other errors are not hidden: " + timedOut.Message);
        Check(timedOut.Message == "The runs couldn't be read: The request channel timed out" && timedOut.Diagnostics.Any(d => d.StartsWith("FAILED: TimeoutException")), "other errors keep their type in the details");

        var env = "8f2c1a8e-5f53-4d3c-9b1e-2a7e0e0c9d11";
        var uid = Guid.NewGuid();
        Check(PowerAutomateLinks.RunUrl(env, uid, "08584ABC") == $"https://make.powerautomate.com/environments/{env}/flows/{uid}/runs/08584ABC", "run address in Power Automate");
        Check(PowerAutomateLinks.RunUrl(null, uid, "x") == null && PowerAutomateLinks.RunUrl(env, null, "x") == null && PowerAutomateLinks.RunUrl(env, uid, "../x") == null, "no address when something is unknown or odd");
        Check(PowerAutomateLinks.FlowUrl(env, uid).EndsWith($"/flows/{uid}/details"), "flow address unchanged");
        var report = failed.ErrorReport("https://run");
        Check(report.Contains("Flow: Account sync") && report.Contains("Error code: ActionFailed") && report.Contains("403 Forbidden") && report.Contains(failed.RunName) && report.EndsWith("https://run"), "Copy error text");
        Check(new FlowRun { Duration = TimeSpan.FromMilliseconds(850) }.DurationText == "850 ms" && new FlowRun { Duration = TimeSpan.FromMinutes(130) }.DurationText == "2 h 10 min", "duration texts");
    }

    /// <summary>A colour of the kit's Theme (internal to FlowsAsCode.dll), read by reflection</summary>
    static Color KitColor(string name)
    {
        return (Color)typeof(FlowsControl).Assembly.GetType("XrmTools.UI.Theme", true).GetProperty(name).GetValue(null, null);
    }

    static void Pump(int ms)
    {
        var end = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < end)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }

    /// <summary>Screenshot of a window from the X display (DrawToBitmap draws nothing under Mono)</summary>
    static void Shot(Form f, string path)
    {
        if (path == null) return;
        f.Activate();
        Pump(400);
        var b = f.Bounds;
        using (var p = System.Diagnostics.Process.Start("import", $"-window root -crop {b.Width}x{b.Height}+{b.X}+{b.Y} +repage \"{path}\""))
        {
            p.WaitForExit();
        }
    }

    static T Place<T>(T f) where T : Form
    {
        f.StartPosition = FormStartPosition.Manual;
        f.Location = new Point(10, 10);
        return f;
    }

    static void UiChecks(string shots)
    {
        var defaults = Settings.Load();
        Check(!defaults.RunsFailedFirst && !defaults.RunsFailedOnly && defaults.RunsDays == 7 && defaults.ReopenLastSolution, "checks start from default settings, not the user's");

        var fake = new FakeService();
        var on = fake.AddFlow("Account sync (nightly)", Valid, true);
        var off = fake.AddFlow("Notify owner on case", Valid, false);
        var managed = fake.AddFlow("Vendor - managed flow", Valid, true, true);
        fake.AddFlow("Escalate overdue tasks", Valid, true);

        var folder = Path.Combine(Path.GetTempPath(), "fac-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        var form = Place(new Form { Width = 1200, Height = 560, Text = "XrmToolBox - Flows as Code" });
        var control = new FlowsControl { Dock = DockStyle.Fill };
        form.Controls.Add(control);
        form.Show();
        Pump(300);
        Check(control.StartPageShown, "start page shown before any flow is loaded");
        Shot(form, shots == null ? null : Path.Combine(shots, "0-start-page.png"));
        control.LoadForTests(fake, folder);
        Pump(200);
        Check(!control.StartPageShown, "start page hidden once flows are loaded");
        Check(control.Flows.Count == 4 && control.Flows.All(f => f.State == LocalState.NotOnDisk), "listed, not on disk yet");

        var byName = new[] { "Account sync (nightly)", "Escalate overdue tasks", "Notify owner on case", "Vendor - managed flow" };
        Check(control.ShownNames.SequenceEqual(byName), "sorted by name at first");
        control.SortBy(1);
        Check(control.ShownNames.SequenceEqual(new[] { "Account sync (nightly)", "Escalate overdue tasks", "Vendor - managed flow", "Notify owner on case" }), "On / Off click: on first, then by name");
        control.SortBy(1);
        Check(control.ShownNames.First() == "Notify owner on case", "second click: off first");
        control.SortBy(2);
        Check(control.ShownNames.First() == "Vendor - managed flow", "Managed click: managed first");
        control.SortBy(0);
        control.SortBy(0);
        Check(control.ShownNames.SequenceEqual(byName.Reverse()), "Flow clicked twice: names descending");
        control.SortBy(0);
        Check(control.ShownNames.SequenceEqual(byName), "Flow clicked again: names ascending");

        typeof(FlowsControl).GetMethod("SaveToFolder", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(control, new object[] { control.Flows.ToList() });
        Check(control.Flows.All(f => f.State == LocalState.Same && File.Exists(f.LocalPath)), "saved: every file the same as the organization");
        Check(File.Exists(Path.Combine(folder, FlowLinks.FileName)), "links file written");

        var onFlow = control.Flows.Single(f => f.Id == on);
        var offFlow = control.Flows.Single(f => f.Id == off);
        File.WriteAllText(onFlow.LocalPath, File.ReadAllText(onFlow.LocalPath).Replace("\"@utcNow()\"", "\"@addDays(utcNow(), 1)\""));
        File.WriteAllText(offFlow.LocalPath, File.ReadAllText(offFlow.LocalPath).Replace("\"Today\": {", "\"Yesterday\": {"));
        var waited = 0;
        while (waited < 4000 && (onFlow.State != LocalState.Changed || offFlow.State != LocalState.Invalid))
        {
            Pump(100);
            waited += 100;
        }
        Check(onFlow.State == LocalState.Changed, "saved file seen by the watcher: changed");
        Check(offFlow.State == LocalState.Invalid && offFlow.LocalCheck.Errors.Any(e => e.Contains("runs after \"Today\"")), "broken file flagged with the error");
        Check(control.NoticeText != null && control.NoticeText.Contains("Account sync (nightly)"), "notification bar names the files read again: " + control.NoticeText);
        var details = control.GetWatchDetails();
        Check(details.Contains("Watching 4 linked file(s) in 1 folder(s)") && details.Contains("It is a linked file"), "watch details explain what is watched");

        var search = (ToolStripTextBox)typeof(FlowsControl).GetField("txtSearch", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(control);
        var list = (ListView)typeof(FlowsControl).GetField("lv", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(control);
        var hiddenFlow = list.Items.Cast<ListViewItem>().First(i => !i.Text.ToUpperInvariant().Contains("SYNC"));
        hiddenFlow.Checked = true;
        var checkedId = ((CloudFlow)hiddenFlow.Tag).Id;
        search.Text = "no results";
        search.Text = "SYNC";
        Pump(350);
        var bulk = (List<CloudFlow>)typeof(FlowsControl).GetMethod("GetTickedOrAll", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(control, null);
        Check(bulk.Count == 1 && bulk[0].Id == checkedId, "hidden checks do not fall back to saving all flows");
        Check(list.Items.Count == 1 && list.Items[0].Text == "Account sync (nightly)", "search filters the list by name");
        search.Text = string.Empty;
        Pump(50);
        Check(list.Items.Count == 4, "clearing the search shows every flow");

        Check(list.CheckedItems.Count == 1, "clearing search restores checks");
        list.CheckedItems[0].Checked = false;

        // Someone else changes the off flow on the organization meanwhile
        fake.Records[off]["clientdata"] = Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "theirs");
        File.WriteAllText(control.Flows.Single(f => f.Id == managed).LocalPath, Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "mine"));
        typeof(FlowsControl).GetMethod("RefreshFromDisk", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(control, null);
        Pump(200);
        Shot(form, shots == null ? null : Path.Combine(shots, "1-flows-list.png"));

        File.WriteAllText(offFlow.LocalPath, Edit(Valid, o => o["properties"]["definition"]["actions"]["Today"]["inputs"] = "mine"));
        typeof(FlowsControl).GetMethod("RefreshFromDisk", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(control, null);

        var service = new FlowService(fake);
        var candidates = control.Flows.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid)
            .Select(f => new PushCandidate { Flow = f, Server = service.Get(f.Id), Check = FlowJson.Check(f.LocalContent) }).ToList();
        Check(candidates.Count == 3, "three changed flows offered");
        Check(candidates.Single(c => c.Flow.Id == off).ChangedOnOrganization, "change by someone else detected");
        Check(!candidates.Single(c => c.Flow.Id == managed).CanPush, "managed flow can't be pushed");

        using (var dialog = Place(new PushDialog(candidates, "Contoso DEV", "https://contoso-dev.crm.dynamics.com")))
        {
            dialog.Show();
            Pump(200);
            var ticked = dialog.Selected.Select(c => c.Flow.Id).ToList();
            Check(ticked.SequenceEqual(new[] { on }), "only the safe flow ticked by default");
            Check(dialog.BtnPush.Text == "Push 1 flow(s)", "button counts the flows: " + dialog.BtnPush.Text);
            Shot(dialog, shots == null ? null : Path.Combine(shots, "2-push-dialog.png"));
            dialog.Close();
        }

        var conflict = candidates.Single(c => c.Flow.Id == off);
        // The compare and help windows are the kit's (internal to FlowsAsCode.dll), so the checks build them by reflection
        var kitAsm = typeof(FlowsControl).Assembly;
        var comparisonType = kitAsm.GetType("XrmTools.UI.Comparison", true);
        var compareType = kitAsm.GetType("XrmTools.UI.CompareForm", true);
        var comparisons = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(comparisonType));
        comparisons.Add(Activator.CreateInstance(comparisonType, "What someone else changed on the organization", "Changes made on the organization since you loaded this flow.", conflict.Flow.OrganizationContent, conflict.Server.OrganizationContent));
        comparisons.Add(Activator.CreateInstance(comparisonType, "Organization vs your file", "- only on the organization, + only in your file.", conflict.Server.OrganizationContent, conflict.Flow.LocalContent));
        using (var compare = Place((Form)Activator.CreateInstance(compareType, conflict.Flow.Name, comparisons)))
        {
            compare.Show();
            Pump(200);
            Shot(compare, shots == null ? null : Path.Combine(shots, "3-compare.png"));
            compare.Close();
        }

        // Runs tab
        var now = DateTime.UtcNow;
        fake.AddRun(on, "Account sync (nightly)", "Success", now.AddHours(-2), 41.7, null, null, "Scheduled");
        fake.AddRun(on, "Account sync (nightly)", "Failed", now.AddHours(-26), 8.1, "ActionFailed", "An action failed. No dependent actions succeeded. List_accounts: The user with id 3f2... lacks privilege prvReadAccount.", "Scheduled");
        fake.AddRun(off, "Notify owner on case", "Success", now.AddHours(-5), 2.3);
        fake.AddRun(off, "Notify owner on case", "Cancelled", now.AddDays(-3), 600);
        fake.AddRun(managed, "Vendor - managed flow", "Failed", now.AddDays(-1).AddHours(-3), 0.6, "InvalidTemplate", "Unable to process template language expressions in action 'Compose' inputs at line '0' and column '0'.", "Manual");
        control.ShowRunsForTests(fake);
        Pump(200);
        var runsList = control.Runs.List;
        Check(runsList.Items.Count == 5 && control.Runs.MessageText == null, "Runs tab lists the runs: " + runsList.Items.Count);
        // Default order (RunsFailedFirst off): newest first, failed runs where their start time puts them
        var statusOrder = runsList.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text).ToList();
        Check(!control.Runs.FailedFirst && statusOrder.SequenceEqual(new[] { "Success", "Success", "Failed", "Failed", "Cancelled" }), "default order: newest first, failed not moved up: " + string.Join(",", statusOrder));
        var red = KitColor("RowConflict");
        var failedRows = runsList.Items.Cast<ListViewItem>().Where(i => i.SubItems[1].Text == "Failed").ToList();
        Check(red.R > red.G + 60 && red.R > red.B + 60 && failedRows.Count == 2 && failedRows.All(i => i.ForeColor.ToArgb() == red.ToArgb()), "failed runs in red: " + failedRows.Count + " row(s), " + red);
        Shot(form, shots == null ? null : Path.Combine(shots, "5-runs.png"));
        fake.FailQuery = q => q.EntityName == "flowrun" ? new Exception("Could not find an entity named flowrun") : null;
        control.ShowRunsForTests(fake);
        Check(control.Runs.MessageText != null && control.Runs.MessageText.Contains("Flow Run"), "Runs tab explains when run history can't be read");
        fake.FailQuery = q => q.EntityName == "flowrun" ? new TimeoutException("The request channel timed out") : null;
        control.ShowRunsForTests(fake);
        Check(control.Runs.MessageText != null && control.Runs.MessageText.Contains("couldn't be read") && control.Runs.MessageText.Contains("request channel timed out")
            && control.Runs.DetailsText != null && control.Runs.DetailsText.Contains("TimeoutException"), "Runs tab shows other errors with their details");
        fake.FailQuery = q => null;

        var helpType = kitAsm.GetType("XrmTools.UI.HelpForm", true);
        var helpTopics = HelpContent.Topics.Select(t => new KeyValuePair<string, string>(t.Title, t.Body)).ToList();
        using (var help = Place((Form)Activator.CreateInstance(helpType, "Flows as Code - Help", helpTopics)))
        {
            help.Show();
            helpType.GetMethod("SelectTopic").Invoke(help, new object[] { "Pushing changes" });
            Pump(300);
            Shot(help, shots == null ? null : Path.Combine(shots, "4-help.png"));
            help.Close();
        }

        // Guided shell: header stepper, More menu tooltips, StatTiles, and clean 1000 px layout
        Func<Control, IEnumerable<Control>> descendants = null;
        descendants = root => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(descendants(c)));
        var stepper = descendants(control).OfType<StepperBar>().Single();
        var tiles = descendants(control).OfType<StatTile>().ToList();
        Check(stepper.Current == 2 && tiles.Count == 4, "guided review step shows stepper at step 2 and 4 StatTiles");

        var moreMenu = FieldOf<ContextMenuStrip>(control, "moreMenu");
        var untipped = moreMenu.Items.Cast<ToolStripItem>().Where(i => !(i is ToolStripSeparator) && string.IsNullOrWhiteSpace(i.ToolTipText)).Select(i => i.Text).ToList();
        Check(moreMenu.Items.Count > 0 && untipped.Count == 0, "every More menu item has a tooltip: " + string.Join(", ", untipped));

        using (var narrow = new FlowsControl())
        using (var host1000 = new Form { Width = 1000, Height = 700 })
        {
            narrow.Dock = DockStyle.Fill;
            host1000.Controls.Add(narrow);
            host1000.Show();
            host1000.PerformLayout();
            narrow.PerformLayout();
            Application.DoEvents();
            var nHeader = descendants(narrow).OfType<HeaderBar>().Single();
            var nStepper = descendants(narrow).OfType<StepperBar>().Single();
            var nFooter = descendants(narrow).OfType<FooterBar>().Single();
            Check(nStepper.Right <= nHeader.Chip.Left, "stepper fits before env chip at 1000 px");
            Check(nHeader.Chip.Right <= nHeader.Help.Left && nHeader.Help.Right <= nHeader.More.Left && nHeader.More.Right <= nHeader.ClientSize.Width, "header controls fit inside 1000 px width");
            Check(nFooter.Primary.Right <= nFooter.ClientSize.Width, "footer primary button fits inside 1000 px width");
            host1000.Close();
        }

        form.Close();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    static extern IntPtr FindWindow(string className, string windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Waits, pumping messages, until the condition holds or the time is up</summary>
    static void PumpUntil(Func<bool> done, int maxMs)
    {
        var end = DateTime.Now.AddMilliseconds(maxMs);
        while (!done() && DateTime.Now < end) Pump(20);
    }

    /// <summary>Calls a private method of a control, as its menus do</summary>
    static void CallPrivate(object target, string name, params object[] args)
    {
        target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, args);
    }

    /// <summary>Reads a private field of a control</summary>
    static T FieldOf<T>(object target, string name)
    {
        return (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
    }

    static void CreateUiChecks(string shots)
    {
        // The create window: a flow that can be created starts ticked, the others are gray and can't be ticked
        var ready = new CreateCandidate { Link = new FlowLink { Id = Guid.NewGuid(), Name = "Ready flow", File = "ready.json" }, Path = "ready.json", Content = Valid, Check = FlowJson.Check(Valid) };
        // A flow whose only problem is a missing connection reference: it can be created, the reference is created first
        var needs = new CreateCandidate { Link = new FlowLink { Id = Guid.NewGuid(), Name = "Needs flow", File = "needs.json" }, Path = "needs.json", Content = Valid, Check = FlowJson.Check(Valid), Missing = new List<string> { "connection reference x" } };
        var noFile = new CreateCandidate { Link = new FlowLink { Id = Guid.NewGuid(), Name = "No file flow", File = "nofile.json" } };
        var elsewhere = new CreateCandidate { Link = new FlowLink { Id = Guid.NewGuid(), Name = "Elsewhere flow", File = "elsewhere.json" }, Path = "elsewhere.json", Content = Valid, Check = FlowJson.Check(Valid), ExistsElsewhere = true, Missing = new List<string> { "environment variable y" } };
        Check(ready.CanCreate && !ready.NeedsPrerequisites, "a flow with a valid file and nothing missing can be created");
        Check(needs.CanCreate && needs.NeedsPrerequisites && needs.Problem == null, "a missing connection reference alone doesn't block the flow: " + needs.Problem);
        Check(noFile.Problem == "The file was not found." && !noFile.CanCreate, "a flow with no file can't be created");
        Check(!elsewhere.CanCreate && elsewhere.Problem.StartsWith("A flow with this id is already in the organization"), "another problem still blocks a flow that also lacks prerequisites: " + elsewhere.Problem);

        using (var dialog = Place(new CreateDialog(new[] { noFile, needs, ready }, "Contoso core", "Contoso DEV", "https://contoso-dev.crm.dynamics.com")))
        {
            dialog.Show();
            Pump(200);
            var rows = FieldOf<ListView>(dialog, "lv");
            var readyRow = rows.Items.Cast<ListViewItem>().Single(i => ReferenceEquals(i.Tag, ready));
            var needsRow = rows.Items.Cast<ListViewItem>().Single(i => ReferenceEquals(i.Tag, needs));
            var noFileRow = rows.Items.Cast<ListViewItem>().Single(i => ReferenceEquals(i.Tag, noFile));
            Check(readyRow.Checked && needsRow.Checked && !noFileRow.Checked, "flows that can be created start ticked, the one needing prerequisites too; the flow with no file doesn't");
            Check(dialog.Selected.Count == 2 && dialog.Selected.Contains(ready) && dialog.Selected.Contains(needs), "Selected is the two flows that can be created");
            Check(needsRow.SubItems[2].Text == "Ready: creates first connection reference x", "Ready column names what is created first: " + needsRow.SubItems[2].Text);
            Check(needsRow.ForeColor.ToArgb() != KitColor("RowMuted").ToArgb() && noFileRow.ForeColor.ToArgb() == KitColor("RowMuted").ToArgb(), "a flow that needs prerequisites is not muted, a flow with no file is");

            noFileRow.Checked = true;
            Pump(50);
            Check(!noFileRow.Checked, "a flow that can't be created can't be ticked");
            Check(dialog.BtnCreate.Enabled, "Create enabled with a ticked flow");

            readyRow.Checked = false;
            needsRow.Checked = false;
            Pump(50);
            Check(!dialog.BtnCreate.Enabled && dialog.Selected.Count == 0, "unticking the last flows disables Create");

            needsRow.Checked = true;
            Pump(50);
            Check(dialog.BtnCreate.Enabled && dialog.Selected.Count == 1 && ReferenceEquals(dialog.Selected[0], needs), "ticking a flow that needs prerequisites enables Create");

            readyRow.Checked = true;
            Pump(50);
            Check(dialog.BtnCreate.Enabled && dialog.Selected.Count == 2, "ticking the other flow as well keeps Create enabled");
            Shot(dialog, shots == null ? null : Path.Combine(shots, "6-create-dialog.png"));
            dialog.Close();
        }

        // A solution with a flow already in it, a link to a flow outside it, and a link to a new flow
        var fakeUi = new FakeService();
        fakeUi.AddRow("connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        var solution = new FlowSolution { Id = Guid.NewGuid(), Name = "Contoso core", UniqueName = "contoso_core" };
        fakeUi.SolutionIds[solution.UniqueName] = solution.Id;
        var inSolution = fakeUi.AddFlow("Existing flow", Valid, true);
        fakeUi.Join(inSolution, solution.Id);
        var outside = fakeUi.AddFlow("Outside flow", Valid, true);
        var newId = Guid.NewGuid();

        var createFolder = Path.Combine(Path.GetTempPath(), "fac-create-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(createFolder);
        File.WriteAllText(Path.Combine(createFolder, "New flow.json"), Valid);
        File.WriteAllText(Path.Combine(createFolder, "Outside flow.json"), Valid);
        File.WriteAllText(Path.Combine(createFolder, FlowLinks.FileName),
            "{\"flows\":[{\"id\":\"" + newId + "\",\"file\":\"New flow.json\",\"name\":\"New flow\",\"description\":\"Made by a check\"},"
            + "{\"id\":\"" + outside + "\",\"file\":\"Outside flow.json\",\"name\":\"Outside flow\"}]}");

        var detail = new McTools.Xrm.Connection.ConnectionDetail { ConnectionName = "Contoso DEV", WebApplicationUrl = "https://contoso-dev.crm.dynamics.com" };
        var ui = new FlowsControl { Dock = DockStyle.Fill };
        var uiForm = Place(new Form { Width = 1200, Height = 560, Text = "XrmToolBox - Flows as Code" });
        uiForm.Controls.Add(ui);
        uiForm.Show();
        Pump(200);
        ui.UpdateConnection(fakeUi, detail, string.Empty, null);
        // Remembered answer: the environment is a development one, so no question is asked
        FieldOf<Settings>(ui, "settings").SetEnvironmentType(detail.WebApplicationUrl, detail.ConnectionName, true);
        CallPrivate(ui, "TryUseFolder", createFolder, false);

        var createButton = FieldOf<ToolStripMenuItem>(ui, "miCreate");
        CallPrivate(ui, "LoadFlows", (object)null);
        PumpUntil(() => ui.Flows.Count == 2, 5000);
        Check(!createButton.Enabled, "Create new flows disabled after All cloud flows");
        CallPrivate(ui, "LoadFlows", solution);
        PumpUntil(() => ui.Flows.Count == 1, 5000);
        Check(createButton.Enabled, "Create new flows enabled after a solution is loaded, with a folder");

        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            Console.WriteLine("SKIP create run: the message box is answered with Win32 calls, Windows only");
        }
        else
        {
            // Answers the create window with OK, and the result message box with OK, while the checks pump messages
            var rowsSeen = new List<string>();
            var answers = new System.Windows.Forms.Timer { Interval = 100 };
            answers.Tick += (s, e) =>
            {
                var open = Application.OpenForms.OfType<CreateDialog>().FirstOrDefault();
                if (open != null && open.BtnCreate.Enabled)
                {
                    if (rowsSeen.Count == 0)
                    {
                        foreach (var row in FieldOf<ListView>(open, "lv").Items.Cast<ListViewItem>())
                        {
                            rowsSeen.Add(row.Text + "|" + row.SubItems[2].Text + "|" + row.Checked);
                        }
                    }

                    open.BtnCreate.PerformClick();
                }

                var box = FindWindow("#32770", "Create new flows");
                if (box != IntPtr.Zero) PostMessage(box, 0x0010, IntPtr.Zero, IntPtr.Zero);
            };

            answers.Start();
            CallPrivate(ui, "CreateNewFlows");
            PumpUntil(() => ui.ShownNames.Contains("New flow") && fakeUi.Records.ContainsKey(newId), 20000);
            answers.Stop();
            answers.Dispose();

            Check(rowsSeen.Count == 2 && rowsSeen[0] == "New flow|Ready|True" && rowsSeen[1].StartsWith("Outside flow|A flow with this id is already in the organization") && rowsSeen[1].EndsWith("|False"),
                "the create window lists the new flow ticked and the outside flow not: " + string.Join(" ; ", rowsSeen));
            Check(fakeUi.Records.ContainsKey(newId) && fakeUi.CreatedInSolution.ContainsKey(newId) && fakeUi.CreatedInSolution[newId] == solution.UniqueName
                && fakeUi.Records[newId].GetAttributeValue<OptionSetValue>("statecode").Value == 0, "New flow created in the loaded solution, off");
            Check(fakeUi.Log.Count(l => l == "create") == 1 && !fakeUi.CreatedInSolution.ContainsKey(outside), "the flow outside the solution is not created");
            Check(ui.ShownNames.Contains("New flow"), "the list shows New flow after the reload: " + string.Join(", ", ui.ShownNames));
        }

        uiForm.Close();
    }

    /// <summary>
    /// A fake environment for the membership checks: the solutions contoso_core, acting, a hidden one, a managed one
    /// and the system solutions Default, Active and Basic, and the component types of connection references and variables
    /// </summary>
    static FakeService MembershipEnvironment(out Guid coreId)
    {
        var fake = new FakeService();
        coreId = fake.AddSolution("Contoso core", "contoso_core");
        fake.AddSolution("Acting", "acting");
        fake.AddSolution("Hidden one", "hidden", false, false);
        fake.AddSolution("Vendor", "vendor", true);
        fake.AddSolution("Default Solution", "Default");
        fake.AddSolution("Active", "active");
        fake.AddSolution("Basic", "Basic");
        fake.AddRow("solutioncomponentdefinition", "primaryentityname", "connectionreference")["solutioncomponenttype"] = 10;
        fake.AddRow("solutioncomponentdefinition", "primaryentityname", "environmentvariabledefinition")["solutioncomponenttype"] = 380;
        return fake;
    }

    /// <summary>The exception an action throws, or null when it doesn't throw</summary>
    static Exception ErrorOf(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    /// <summary>
    /// Adding and removing a cloud flow's membership of solutions: which solutions hold a flow, what is added with it,
    /// what is refused, the solution choice dialog, the create window's button, and the list's menu items
    /// </summary>
    static void MembershipChecks(string shots)
    {
        var withPrerequisites = WithParameters("{\"Mailbox (new_Mailbox)\":{\"type\":\"String\",\"defaultValue\":\"a@b\",\"metadata\":{\"schemaName\":\"new_Mailbox\"}}}");
        const string core = "contoso_core";
        var fake = MembershipEnvironment(out var coreId);
        var actingId = fake.SolutionIds["acting"];
        var membership = new SolutionMembership(fake);

        // Which solutions hold a flow: visible ones, without the system solutions Default, Active and Basic
        var flowA = fake.AddFlow("Flow A", Valid, true);
        foreach (var unique in new[] { core, "acting", "hidden", "Default", "active", "Basic" }) fake.Join(flowA, fake.SolutionIds[unique]);
        var solutionsA = membership.SolutionsOf(flowA);
        Check(solutionsA.Select(s => s.UniqueName).SequenceEqual(new[] { "acting", core }), "solutions of a flow: visible, without Default, Active or Basic: " + string.Join(", ", solutionsA.Select(s => s.UniqueName)));
        Check(solutionsA.Single(s => s.UniqueName == "acting").Name == "Acting" && solutionsA.Single(s => s.UniqueName == "acting").Id == actingId, "names and ids of the solutions read");

        var flowB = fake.AddFlow("Flow B", Valid, true);
        fake.Join(flowB, coreId);
        fake.Join(flowB, fake.SolutionIds["vendor"]);
        var solutionsB = membership.SolutionsOf(flowB);
        Check(solutionsB.Any(s => s.UniqueName == "vendor" && s.IsManaged) && solutionsB.Any(s => s.UniqueName == core && !s.IsManaged), "a managed solution still holds the flow and is marked managed");
        Check(membership.SolutionsOf(Guid.NewGuid()).Count == 0, "a flow in no solution: empty list");

        // Component types: looked up once per table, unknown tables give a message
        Check(membership.ComponentType("connectionreference") == 10 && membership.ComponentType("environmentvariabledefinition") == 380, "component types of connection references and variables");
        var reads = fake.Queries.Count;
        membership.ComponentType("connectionreference");
        Check(fake.Queries.Count == reads, "a component type is read once, then kept");
        var unknown = ErrorOf(() => membership.ComponentType("nosuchtable"));
        Check(unknown is InvalidOperationException && unknown.Message.Contains("nosuchtable"), "unknown table: a clear message, for the caller to catch: " + (unknown == null ? "no error" : unknown.Message));

        // Add: the flow only, then with its prerequisites (variables first), never with required components
        var flowC = fake.AddFlow("Flow C", Valid, false);
        fake.Log.Clear();
        fake.Requests.Clear();
        var linesC = membership.Add(flowC, "Flow C", core, false);
        Check(linesC.SequenceEqual(new[] { "Added Flow C to contoso_core." }) && string.Join(",", fake.Log) == "addcomponent 29 contoso_core",
            "add a flow: one line, one request: " + string.Join(" | ", linesC) + " / " + string.Join(",", fake.Log));
        Check(membership.SolutionsOf(flowC).Any(s => s.UniqueName == core), "the added flow is now in the solution");

        var flowD = fake.AddFlow("Flow D", withPrerequisites, true);
        fake.AddRow("connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        fake.AddRow("environmentvariabledefinition", "schemaname", "new_Mailbox");
        fake.Log.Clear();
        fake.Requests.Clear();
        var linesD = membership.Add(flowD, "Flow D", core, true);
        Check(linesD.SequenceEqual(new[] { "Added Flow D to contoso_core.", "Added new_Mailbox to contoso_core.", "Added new_Dataverse to contoso_core." }),
            "with prerequisites: the flow, then its variable and connection reference: " + string.Join(" | ", linesD));
        Check(string.Join(",", fake.Log) == "addcomponent 29 contoso_core,addcomponent 380 contoso_core,addcomponent 10 contoso_core",
            "each item added with the component type of its table: " + string.Join(",", fake.Log));
        Check(fake.Requests.OfType<AddSolutionComponentRequest>().Count() == 3 && fake.Requests.OfType<AddSolutionComponentRequest>().All(r => !r.AddRequiredComponents),
            "AddRequiredComponents is never set: no whole tables come along");
        var variableId = RowOf(fake, "environmentvariabledefinition", "schemaname", "new_Mailbox").Id;
        var referenceId = RowOf(fake, "connectionreference", "connectionreferencelogicalname", "new_Dataverse").Id;
        Check(fake.IsMember(variableId, coreId, 380) && fake.IsMember(referenceId, coreId, 10), "the variable and the connection reference are in the solution");

        // A name that doesn't exist here is reported, not added
        var sparse = MembershipEnvironment(out var sparseCore);
        var flowE = sparse.AddFlow("Flow E", withPrerequisites, true);
        var linesE = new SolutionMembership(sparse).Add(flowE, "Flow E", core, true);
        Check(linesE.SequenceEqual(new[] { "Added Flow E to contoso_core.", "new_Mailbox doesn't exist in this environment: not added.", "new_Dataverse doesn't exist in this environment: not added." })
            && sparse.Log.Count == 1, "missing prerequisites reported, the flow still added: " + string.Join(" | ", linesE));

        // Add failures are lines: no throw, and nothing is tried after a refused flow
        var failing = MembershipEnvironment(out var failCore);
        var flowF = failing.AddFlow("Flow F", withPrerequisites, true);
        failing.FailRequest = r => r is AddSolutionComponentRequest ? new InvalidOperationException("Privilege missing") : null;
        var linesF = new SolutionMembership(failing).Add(flowF, "Flow F", core, true);
        Check(linesF.Count == 1 && linesF[0] == "Flow F couldn't be added to contoso_core: Privilege missing" && failing.Log.SequenceEqual(new[] { "FAILED addcomponent 29 contoso_core" }),
            "refused add: a line and no throw, prerequisites not tried: " + string.Join(" | ", linesF));
        var unknownSolution = membership.Add(flowC, "Flow C", "nosuch", false);
        Check(unknownSolution.Count == 1 && unknownSolution[0].StartsWith("Flow C couldn't be added to nosuch:"), "unknown solution: a line, no throw: " + string.Join(" | ", unknownSolution));

        // Remove: refused when it is the only solution, allowed when another one holds the flow
        var flowG = fake.AddFlow("Flow G", Valid, false);
        fake.Join(flowG, coreId);
        fake.Log.Clear();
        var refused = membership.Remove(flowG, "Flow G", core);
        Check(refused == "Flow G is only in contoso_core: removing it would leave it outside every solution, where this tool can't see it." && fake.Log.Count == 0,
            "the only solution: removal refused, nothing sent: " + refused);

        var flowH = fake.AddFlow("Flow H", Valid, false);
        fake.Join(flowH, coreId);
        fake.Join(flowH, actingId);
        fake.Log.Clear();
        var removedH = membership.Remove(flowH, "Flow H", core);
        Check(removedH == "Removed Flow H from contoso_core; it stays in acting." && string.Join(",", fake.Log) == "removecomponent 29 contoso_core",
            "in two solutions: removed from one, one request: " + removedH + " / " + string.Join(",", fake.Log));
        Check(membership.SolutionsOf(flowH).Select(s => s.UniqueName).SequenceEqual(new[] { "acting" }) && fake.Records.ContainsKey(flowH),
            "the flow still exists, and is still in the other solution");

        // Removing a flow leaves the connection reference and variable it uses in the solution: other flows may use them
        fake.Join(flowD, actingId);
        fake.Log.Clear();
        var removedD = membership.Remove(flowD, "Flow D", core);
        Check(removedD == "Removed Flow D from contoso_core; it stays in acting." && string.Join(",", fake.Log) == "removecomponent 29 contoso_core",
            "removing a flow sends one request, for the flow only: " + removedD);
        Check(fake.IsMember(variableId, coreId, 380) && fake.IsMember(referenceId, coreId, 10), "its variable and connection reference stay in the solution");

        var flowI = fake.AddFlow("Flow I", Valid, false);
        fake.Join(flowI, coreId);
        fake.Join(flowI, actingId);
        fake.FailRequest = r => r is RemoveSolutionComponentRequest ? new InvalidOperationException("Privilege missing") : null;
        var refusedByDataverse = membership.Remove(flowI, "Flow I", core);
        fake.FailRequest = r => null;
        Check(refusedByDataverse == "Flow I couldn't be removed from contoso_core: Privilege missing" && fake.IsMember(flowI, coreId, 29),
            "refused removal: a message, nothing changed: " + refusedByDataverse);

        var flowJ = fake.AddFlow("Flow J", Valid, false);
        fake.Join(flowJ, actingId);
        Check(membership.Remove(flowJ, "Flow J", core) == "Flow J isn't in contoso_core: nothing to remove.", "a flow not in the solution: nothing to remove");

        // System solutions are never offered as targets: a fake GetSolutions result that holds Default, Active and Basic
        var readSolutions = new FlowService(fake).GetSolutions();
        var systemNames = new[] { "Default", "Active", "Basic" };
        Check(systemNames.All(n => readSolutions.Any(s => string.Equals(s.UniqueName, n, StringComparison.OrdinalIgnoreCase))),
            "the fake GetSolutions result holds Default, Active and Basic: " + string.Join(", ", readSolutions.Select(s => s.UniqueName)));
        var targets = SolutionMembership.TargetsOf(readSolutions, coreId);
        Check(targets.Select(s => s.UniqueName).SequenceEqual(new[] { "acting" }),
            "Default, Active, Basic, managed and the loaded solution are not offered as targets: " + string.Join(", ", targets.Select(s => s.UniqueName)));
        Check(SolutionMembership.TargetsOf(new[] { new FlowSolution { Id = Guid.NewGuid(), Name = "Lower", UniqueName = "default" } }, null).Count == 0
            && SolutionMembership.IsSystemSolution("BASIC") && !SolutionMembership.IsSystemSolution("contoso_core"), "system names are matched without case");
        using (var offer = new SolutionChoice(readSolutions, "Add to solution", "Pick.", null, false))
        {
            Check(FieldOf<ListView>(offer, "lv").Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text).SequenceEqual(new[] { "acting", core }),
                "the picker lists no Default, Active or Basic, even when given them");
        }

        // The solution choice: managed solutions not listed, OK only with a solution ticked, the checkbox
        var choices = new List<FlowSolution>
        {
            new FlowSolution { Id = coreId, Name = "Contoso core", UniqueName = core },
            new FlowSolution { Id = actingId, Name = "Acting", UniqueName = "acting" },
            new FlowSolution { Id = fake.SolutionIds["vendor"], Name = "Vendor", UniqueName = "vendor", IsManaged = true }
        };
        using (var choice = Place(new SolutionChoice(choices, "Add to solution", "Pick the solutions the flows are added to.", null, true)))
        {
            choice.Show();
            Pump(200);
            var list = FieldOf<ListView>(choice, "lv");
            var box = FieldOf<CheckBox>(choice, "chkPrerequisites");
            Check(list.Items.Count == 2 && list.Items.Cast<ListViewItem>().All(i => i.SubItems[1].Text != "vendor"), "managed solutions are not listed: " + list.Items.Count + " row(s)");
            Check(!choice.BtnOk.Enabled && choice.Selected.Count == 0, "OK disabled with nothing ticked");

            list.Items.Cast<ListViewItem>().Single(i => i.SubItems[1].Text == "acting").Checked = true;
            Pump(50);
            Check(choice.BtnOk.Enabled && choice.Selected.Count == 1 && choice.Selected[0].UniqueName == "acting", "OK enabled once a solution is ticked");
            Check(box.Visible && box.Checked && choice.WithPrerequisites, "the prerequisites checkbox is shown and ticked by default");
            box.Checked = false;
            Check(!choice.WithPrerequisites, "unticking the checkbox: no prerequisites");
            Shot(choice, shots == null ? null : Path.Combine(shots, "7-solution-choice.png"));
            choice.Close();
        }

        using (var preset = new SolutionChoice(choices, "Add to solution", "Pick.", new[] { "acting" }, false))
        {
            Check(preset.Selected.Count == 1 && preset.Selected[0].UniqueName == "acting" && preset.BtnOk.Enabled, "a solution named in advance starts ticked");
            Check(!preset.WithPrerequisites && !FieldOf<CheckBox>(preset, "chkPrerequisites").Visible, "no prerequisites checkbox when not asked");
        }

        // The create window's button for other solutions
        var ready = new CreateCandidate { Link = new FlowLink { Id = Guid.NewGuid(), Name = "Ready flow", File = "ready.json" }, Path = "ready.json", Content = Valid, Check = FlowJson.Check(Valid) };
        var others = choices.Where(s => s.UniqueName != core && !s.IsManaged).ToList();
        using (var noOthers = Place(new CreateDialog(new[] { ready }, "Contoso core", "Contoso DEV", "https://contoso-dev.crm.dynamics.com")))
        using (var withOthers = Place(new CreateDialog(new[] { ready }, "Contoso core", "Contoso DEV", "https://contoso-dev.crm.dynamics.com", others)))
        {
            Check(!noOthers.BtnAddSolutions.Enabled && withOthers.BtnAddSolutions.Enabled, "the add-to-solutions button needs another unmanaged solution");
            Check(withOthers.ExtraSolutions.Count == 0, "no extra solutions until picked");
        }

        // The list's context menu: Add needs an unmanaged flow picked; Remove needs one too, and a solution loaded (not All cloud flows)
        var menuFake = MembershipEnvironment(out var menuCore);
        var inCore = menuFake.AddFlow("Menu core flow", Valid, false);
        menuFake.Join(inCore, menuCore);
        var managedInCore = menuFake.AddFlow("Menu managed flow", Valid, true, true);
        menuFake.Join(managedInCore, menuCore);
        menuFake.AddFlow("Menu outside flow", Valid, false);

        var menuUi = new FlowsControl { Dock = DockStyle.Fill };
        var menuForm = Place(new Form { Width = 1200, Height = 560, Text = "XrmToolBox - Flows as Code" });
        menuForm.Controls.Add(menuUi);
        menuForm.Show();
        Pump(200);
        FieldOf<Settings>(menuUi, "settings").ReopenLastSolution = false;
        menuUi.UpdateConnection(menuFake, new McTools.Xrm.Connection.ConnectionDetail { ConnectionName = "Contoso DEV", WebApplicationUrl = "https://contoso-dev.crm.dynamics.com" }, string.Empty, null);
        CallPrivate(menuUi, "LoadFlows", new FlowSolution { Id = menuCore, Name = "Contoso core", UniqueName = core });
        PumpUntil(() => menuUi.Flows.Count == 2, 5000);

        var rows = FieldOf<ListView>(menuUi, "lv");
        var menu = FieldOf<ContextMenuStrip>(menuUi, "contextMenu");
        var addItem = FieldOf<ToolStripMenuItem>(menuUi, "miAddToSolution");
        var removeItem = FieldOf<ToolStripMenuItem>(menuUi, "miRemoveFromSolution");
        var onOpening = typeof(ToolStripDropDown).GetMethod("OnOpening", BindingFlags.NonPublic | BindingFlags.Instance);
        // Selects these flows, then opens the context menu as a right-click does; the menu's Opening handler sets its items
        Func<Guid[], bool> openMenuFor = ids =>
        {
            foreach (ListViewItem row in rows.Items) row.Selected = ids.Contains(((CloudFlow)row.Tag).Id);
            var args = new System.ComponentModel.CancelEventArgs();
            onOpening.Invoke(menu, new object[] { args });
            return !args.Cancel;
        };
        Check(openMenuFor(new[] { inCore }) && addItem.Enabled && removeItem.Enabled, "an unmanaged flow in the loaded solution: Add and Remove enabled");
        Check(openMenuFor(new[] { managedInCore }) && !addItem.Enabled && !removeItem.Enabled, "a managed flow: neither Add nor Remove");

        CallPrivate(menuUi, "LoadFlows", (object)null);
        PumpUntil(() => menuUi.Flows.Count == 3, 5000);
        Check(openMenuFor(new[] { inCore }) && addItem.Enabled && !removeItem.Enabled, "All cloud flows: Add enabled, Remove from this solution disabled");
        menuForm.Close();
    }

    static void ConnectionReferenceChecks(string shots)
    {
        // Connector name formatting
        Check(ConnectionReferenceService.FormatConnectorName("/providers/Microsoft.PowerApps/apis/shared_sharepointonline") == "SharePoint Online",
            "connector name formatted: SharePoint Online");
        Check(ConnectionReferenceService.FormatConnectorName("/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps") == "Dataverse",
            "connector name formatted: Dataverse");
        Check(ConnectionReferenceService.FormatConnectorName("/providers/Microsoft.PowerApps/apis/shared_custom_api") == "Custom Api",
            "connector name fallback title-cases words");

        var fake = new FakeService();
        var solId = fake.AddSolution("Contoso core", "contoso_core");
        const string spConnector = "/providers/Microsoft.PowerApps/apis/shared_sharepointonline";
        const string dvConnector = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps";
        var existingConnId = Guid.NewGuid().ToString();

        var dvRefId = fake.AddConnectionReference("new_Dataverse", "Dataverse Main", dvConnector, existingConnId);
        var spRefId = fake.AddConnectionReference("cr_sharedsharepointonline_12345", "SharePoint Online", spConnector, null);
        var outsideRefId = fake.AddConnectionReference("new_OtherDv", "Other Dataverse", dvConnector, Guid.NewGuid().ToString());
        fake.Join(dvRefId, solId, FakeService.ConnectionReferenceComponent);
        fake.Join(spRefId, solId, FakeService.ConnectionReferenceComponent);

        var spFlowJson = Edit(Valid, o =>
        {
            var refs = (Newtonsoft.Json.Linq.JObject)o["properties"]["connectionReferences"];
            refs["shared_sharepointonline"] = Newtonsoft.Json.Linq.JObject.Parse(
                "{\"runtimeSource\":\"embedded\",\"connection\":{\"connectionReferenceLogicalName\":\"cr_sharedsharepointonline_12345\"},\"api\":{\"name\":\"shared_sharepointonline\"}}");
        });
        var flow1 = fake.AddFlow("Flow One", spFlowJson, false);
        var flow2 = fake.AddFlow("Flow Two", Valid, true);
        fake.Join(flow1, solId);
        fake.Join(flow2, solId);

        var refService = new ConnectionReferenceService(fake);
        var solRefs = refService.GetForSolution(solId);
        Check(solRefs.Count == 2 && solRefs.Any(r => r.Id == dvRefId && r.IsBound) && solRefs.Any(r => r.Id == spRefId && !r.IsBound),
            "solution connection references retrieved with bound/unbound status");
        var spItem = solRefs.Single(r => r.Id == spRefId);
        var dvItem = solRefs.Single(r => r.Id == dvRefId);
        Check(spItem.UsedByFlowNames.SequenceEqual(new[] { "Flow One" }) && dvItem.UsedByFlowNames.SequenceEqual(new[] { "Flow One", "Flow Two" }),
            "solution connection references record which flows use them");

        var flowRefs = refService.GetForFlows(new[] { flow2 });
        Check(flowRefs.Count == 1 && flowRefs[0].Id == dvRefId && flowRefs[0].UsedByFlowNames.SequenceEqual(new[] { "Flow Two" }),
            "GetForFlows resolves only references used by the specified flows");

        var byConnector = refService.GetExistingConnectionIdsByConnector();
        Check(byConnector.ContainsKey(dvConnector) && byConnector[dvConnector].Count == 2 && !byConnector.ContainsKey(spConnector),
            "reusable connection ids grouped by connector");
        var reusableForDv = refService.GetExistingReferencesForConnector(dvConnector);
        Check(reusableForDv.Count == 2 && reusableForDv.Any(r => r.Id == outsideRefId),
            "GetExistingReferencesForConnector finds bound references across the environment");

        // Pre-activation and pre-push diagnostics block unbound connection references
        var flowService = new FlowService(fake);
        var unboundList = flowService.CheckConnectionReferencesBound(flow1);
        Check(unboundList.SequenceEqual(new[] { "cr_sharedsharepointonline_12345" }),
            "CheckConnectionReferencesBound detects unbound reference: " + string.Join(", ", unboundList));
        var setStateError = ErrorOf(() => flowService.SetState(flow1, true));
        Check(setStateError != null && setStateError.Message == "Flow 'Flow One' cannot be turned on because connection reference 'cr_sharedsharepointonline_12345' is not bound to a connection.",
            "SetState prevents turning on flow with unbound connection reference: " + (setStateError?.Message ?? "none"));
        Check(((OptionSetValue)fake.Records[flow1]["statecode"]).Value == 0, "blocked flow remains off");

        var bulkResults = flowService.SetStates(new[] { flowService.Get(flow1) }, true);
        Check(bulkResults.Count == 1 && !bulkResults[0].Changed && bulkResults[0].Error != null
            && bulkResults[0].Message.Contains("cr_sharedsharepointonline_12345"),
            "SetStates reports unbound connection reference failure without throwing");

        // Push on an active flow whose new definition adds an unbound connection reference updates definition and leaves flow off with diagnostic
        fake.Log.Clear();
        var pushBlocked = flowService.Push(flow2, spFlowJson);
        Check(pushBlocked.Updated && pushBlocked.LeftOff && pushBlocked.Message.Contains("cr_sharedsharepointonline_12345"),
            "Push refuses to turn flow back on when new definition uses an unbound reference: " + pushBlocked.Message);

        // Bind and clear
        var newSpConnId = Guid.NewGuid().ToString();
        refService.Bind(spRefId, newSpConnId);
        Check((string)fake.Records[spRefId]["connectionid"] == newSpConnId, "Bind updates connectionid");
        Check(flowService.CheckConnectionReferencesBound(flow1).Count == 0, "no unbound references after Bind");
        flowService.SetState(flow1, true);
        Check(((OptionSetValue)fake.Records[flow1]["statecode"]).Value == 1, "flow turns on once bound");

        refService.Clear(spRefId);
        Check(fake.Records[spRefId]["connectionid"] == null, "Clear sets connectionid to null");

        // Config file (.flows/connections.<env>.json & flows.links.json) and auto-binding in FlowCreator
        var folder = Path.Combine(Path.GetTempPath(), "fac-connref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var cfg = new ConnectionReferenceConfig();
        var configuredSpConnId = Guid.NewGuid().ToString();
        cfg.Set("cr_fromconfig", "SharePoint Config", spConnector, configuredSpConnId);
        cfg.Save(folder, "Contoso DEV");
        var loadedCfg = ConnectionReferenceConfig.Load(folder, "Contoso DEV");
        Check(loadedCfg.ResolveConnectionId("cr_fromconfig", spConnector) == configuredSpConnId,
            "ConnectionReferenceConfig saves and loads from .flows/connections.<env>.json");

        File.WriteAllText(Path.Combine(folder, FlowLinks.FileName),
            "{\"flows\":[],\"connectionReferences\":{\"cr_fromlinks\":{\"displayName\":\"Links SP\",\"connectorId\":\"" + spConnector + "\",\"connectionId\":\"" + configuredSpConnId + "\"}}}");
        var mergedCfg = ConnectionReferenceConfig.Load(folder, "OtherEnv");
        Check(mergedCfg.ResolveConnectionId("cr_fromlinks") == configuredSpConnId,
            "ConnectionReferenceConfig loads entries from flows.links.json");

        var autoBindFake = new FakeService();
        autoBindFake.AddSolution("Core", "core");
        autoBindFake.AddConnectionReference("existing_dv", "Existing DV", dvConnector, existingConnId);
        var autoDef = Edit(Valid, o =>
        {
            var refs = (Newtonsoft.Json.Linq.JObject)o["properties"]["connectionReferences"];
            refs["shared_sharepointonline"] = Newtonsoft.Json.Linq.JObject.Parse(
                "{\"runtimeSource\":\"embedded\",\"connection\":{\"connectionReferenceLogicalName\":\"cr_fromconfig\"},\"api\":{\"name\":\"shared_sharepointonline\"}}");
        });
        var creator = new FlowCreator(autoBindFake, loadedCfg);
        var createLines = creator.CreatePrerequisites(autoDef, "core");
        var createdDv = RowOf(autoBindFake, "connectionreference", "connectionreferencelogicalname", "new_Dataverse");
        var createdSp = RowOf(autoBindFake, "connectionreference", "connectionreferencelogicalname", "cr_fromconfig");
        Check(createdDv != null && createdDv.GetAttributeValue<string>("connectionid") == existingConnId,
            "FlowCreator reuses existing connection id for matching connector");
        Check(createdSp != null && createdSp.GetAttributeValue<string>("connectionid") == configuredSpConnId
            && createdSp.GetAttributeValue<string>("connectionreferencedisplayname") == "SharePoint Config",
            "FlowCreator auto-binds connection id and display name from ConnectionReferenceConfig");
        Check(createLines.All(l => l.Contains("bound to connection")),
            "CreatePrerequisites reports bound creation: " + string.Join(" | ", createLines));

        // PowerApps URL helper
        var envGuid = Guid.NewGuid().ToString();
        var url = PowerAutomateLinks.ConnectionReferenceUrl(envGuid, solId, spRefId);
        Check(url == $"https://make.powerapps.com/environments/{envGuid}/solutions/{solId}/objects/connectionreferences/{spRefId}",
            "ConnectionReferenceUrl matches Power Apps format");

        // UI dialog checks
        var uiRefs = refService.GetForSolution(solId);
        using (var dialog = Place(new ConnectionReferencesDialog(fake, uiRefs, "Connection references in Contoso core", envGuid, solId, folder, "Contoso DEV")))
        {
            dialog.Show();
            Pump(200);
            var lv = FieldOf<ListView>(dialog, "lv");
            Check(lv.Items.Count == 2, "ConnectionReferencesDialog lists all references");
            var spRow = lv.Items.Cast<ListViewItem>().Single(i => ((ConnectionReferenceItem)i.Tag).Id == spRefId);
            Check(spRow.SubItems[0].Text.Contains("Unbound") && spRow.SubItems[4].Text == "(Unbound)",
                "unbound row displays Unbound status");
            dialog.BindItem((ConnectionReferenceItem)spRow.Tag, configuredSpConnId);
            Pump(50);
            Check(((ConnectionReferenceItem)lv.Items.Cast<ListViewItem>().Single(i => ((ConnectionReferenceItem)i.Tag).Id == spRefId).Tag).IsBound
                && dialog.Changed,
                "BindItem updates row status and marks dialog changed");
            Check(ConnectionReferenceConfig.Load(folder, "Contoso DEV").ResolveConnectionId("cr_sharedsharepointonline_12345") == configuredSpConnId,
                "BindItem persists binding to environment config file");
            dialog.ClearItem((ConnectionReferenceItem)lv.Items.Cast<ListViewItem>().Single(i => ((ConnectionReferenceItem)i.Tag).Id == spRefId).Tag);
            Check(!((ConnectionReferenceItem)lv.Items.Cast<ListViewItem>().Single(i => ((ConnectionReferenceItem)i.Tag).Id == spRefId).Tag).IsBound,
                "ClearItem unbinds row");
            Shot(dialog, shots == null ? null : Path.Combine(shots, "8-connection-references.png"));
            dialog.Close();
        }

        // BindConnectionDialog offers reusable references for the same connector
        using (var bindDialog = new BindConnectionDialog(spItem, reusableForDv))
        {
            var cmb = FieldOf<ComboBox>(bindDialog, "cmbExisting");
            Check(cmb.Items.Count == 3 && cmb.Items[0].ToString().StartsWith("Reuse connection from existing reference:")
                && bindDialog.ConnectionId == reusableForDv[0].ConnectionId,
                "BindConnectionDialog lists reusable references and selects the first");
        }

        // FlowsControl context menu and More menu enablement for connection references
        using (var crControl = new FlowsControl())
        using (var crHost = Place(new Form { Width = 1200, Height = 560, Text = "XrmToolBox - Flows as Code" }))
        {
            crHost.Controls.Add(crControl);
            crHost.Show();
            Pump(150);
            FieldOf<Settings>(crControl, "settings").ReopenLastSolution = false;
            crControl.UpdateConnection(fake, new McTools.Xrm.Connection.ConnectionDetail { ConnectionName = "Contoso DEV", WebApplicationUrl = "https://contoso-dev.crm.dynamics.com" }, string.Empty, null);
            CallPrivate(crControl, "LoadFlows", new FlowSolution { Id = solId, Name = "Contoso core", UniqueName = "contoso_core" });
            PumpUntil(() => crControl.Flows.Count == 2, 5000);
            var miSolRefs = FieldOf<ToolStripMenuItem>(crControl, "miSolutionConnectionReferences");
            Check(miSolRefs.Enabled, "More > Connection references in solution enabled when a solution is loaded");
            CallPrivate(crControl, "LoadFlows", (object)null);
            PumpUntil(() => !miSolRefs.Enabled, 5000);
            Check(!miSolRefs.Enabled, "More > Connection references in solution disabled when All cloud flows is loaded");

            XrmTools.UI.Theme.KeepInMemory = true;
            try
            {
                var crHeader = FieldOf<HeaderBar>(crControl, "header");
                var crList = FieldOf<ListView>(crControl, "lv");
                Check(crHeader.ThemeButton != null && crHeader.ThemeButton.Visible && crHeader.ThemeButton.Right <= crHeader.Chip.Left, "header exposes theme toggle before env chip");
                foreach (var kind in XrmTools.UI.Theme.ExplicitThemes)
                {
                    XrmTools.UI.Theme.SetTheme(kind, save: false);
                    Pump(30);
                    var expected = XrmTools.UI.Theme.ForKind(kind);
                    Check(crControl.BackColor.ToArgb() == expected.Page.ToArgb(), "theme " + kind + " updates FlowsAsCode Page background");
                    Check(crList.BackColor.ToArgb() == expected.Surface.ToArgb(), "theme " + kind + " updates FlowsAsCode ListView Surface background");
                }
            }
            finally
            {
                XrmTools.UI.Theme.SetTheme(XrmTools.UI.ThemeKind.System, save: false);
            }
            crHost.Close();
        }
    }
}
