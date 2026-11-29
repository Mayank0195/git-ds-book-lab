// Runner for the book's examples on the Analysis Services engine of Power BI Desktop.
// Usage: Runner PORT JOB.json DATAFOLDER
// For each model in the job: rebuild the model of Desktop's local database (tables
// loaded by Power Query M, calculated tables, columns, measures, relationships,
// roles), refresh it, then run the model's items (DAX queries, M expressions, DMV
// queries, role tests) and print one line per item:  @@R <id> <base64 JSON>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AnalysisServices.Tabular;
using AdomdConnection = Microsoft.AnalysisServices.AdomdClient.AdomdConnection;
using AdomdCommand = Microsoft.AnalysisServices.AdomdClient.AdomdCommand;
using TabularMeasure = Microsoft.AnalysisServices.Tabular.Measure;

class Runner
{
    static string port = "";
    static string dataFolder = "";
    static Server srv;
    static Database db;

    static bool stuck = false;

    static void Emit(string id, JsonObject o)
    {
        string b = Convert.ToBase64String(Encoding.UTF8.GetBytes(o.ToJsonString()));
        Console.WriteLine($"@@R {id} {b}");
    }

    static void Main(string[] args)
    {
        port = args[0];
        var job = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
        dataFolder = Path.GetFullPath(args[2]);
        if (!dataFolder.EndsWith("\\")) dataFolder += "\\";
        srv = new Server();
        for (int k = 0; ; k++)
        {
            srv.Connect($"Data Source=localhost:{port}");
            if (srv.Databases.Count > 0) break;
            srv.Disconnect();
            if (k > 60) throw new Exception("Power BI Desktop did not create its database");
            System.Threading.Thread.Sleep(3000);
        }
        db = srv.Databases[0];
        Console.WriteLine($"engine {srv.Version}, compatibility level {db.CompatibilityLevel}");
        foreach (var mn in job["models"]!.AsArray())
        {
            var model = mn!.AsObject();
            string name = (string)model["name"]!;
            var sw = Stopwatch.StartNew();
            string err = BuildModel(model);
            var status = new JsonObject { ["model"] = name, ["error"] = err, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1) };
            Emit("model:" + name, status);
            Console.WriteLine($"model {name}: {(err ?? "ok")} ({sw.Elapsed.TotalSeconds:F1} s)");
            foreach (var it in model["items"]?.AsArray() ?? new JsonArray())
            {
                var item = it!.AsObject();
                string id = (string)item["id"]!;
                string kind = (string)item["kind"]!;
                JsonObject res;
                if (stuck)
                {
                    Emit(id, new JsonObject { ["error"] = "not attempted: an earlier connection to an external source did not finish", ["timeout"] = true });
                    continue;
                }
                if ((bool?)model["network"] == true)
                {
                    // connections to SQL Server, web or SharePoint sources: Desktop may wait for
                    // credentials indefinitely, so these run last, each with a time limit
                    var task = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { return RunM((string)item["expr"]!, (int?)item["rows"] ?? 50, true); }
                        catch (Exception e) { return new JsonObject { ["error"] = Clean(e.Message) }; }
                    });
                    if (task.Wait(TimeSpan.FromSeconds(90))) Emit(id, task.Result);
                    else
                    {
                        stuck = true;
                        Emit(id, new JsonObject { ["error"] = "the refresh did not finish within 90 seconds and was abandoned (Power BI Desktop was waiting for the data source)", ["timeout"] = true });
                    }
                    continue;
                }
                try
                {
                    res = kind switch
                    {
                        "dax" => RunDax((string)item["query"]!, (string)item["roles"], (string)item["user"]),
                        "m" => RunM((string)item["expr"]!, (int?)item["rows"] ?? 50),
                        "timing" => RunTiming((string)item["query"]!, (int?)item["repeat"] ?? 3),
                        _ => new JsonObject { ["error"] = "unknown kind " + kind }
                    };
                }
                catch (Exception e) { res = new JsonObject { ["error"] = Clean(e.Message) }; }
                Emit(id, res);
            }
        }
    }

    static string Clean(string s) => s.Replace("\r", "").Trim();

    // ---------- model construction ----------
    static void ClearModel(Model m)
    {
        m.Relationships.Clear();
        m.Roles.Clear();
        m.Tables.Clear();
        m.Expressions.Clear();
        m.SaveChanges();
    }

    static string Wrap(string expr) =>
        "let\n    __T = (" + expr + "\n    ),\n" +
        "    __S = Table.Schema(__T)[[Name], [TypeName]],\n" +
        "    __Out = #table({\"Payload\"}, {{ Text.FromBinary(Json.FromValue(Table.ToRecords(__S))) }})\n" +
        "in\n    __Out";

    static DataType MapType(string typeName) => typeName switch
    {
        "Int64.Type" => DataType.Int64,
        "Number.Type" => DataType.Double,
        "Currency.Type" => DataType.Decimal,
        "Decimal.Type" => DataType.Decimal,
        "Percentage.Type" => DataType.Double,
        "Date.Type" => DataType.DateTime,
        "DateTime.Type" => DataType.DateTime,
        "DateTimeZone.Type" => DataType.DateTime,
        "Logical.Type" => DataType.Boolean,
        _ => DataType.String
    };

    static void AddExpressions(Model m, JsonObject model)
    {
        m.Expressions.Add(new NamedExpression
        {
            Name = "DataFolder",
            Kind = ExpressionKind.M,
            Expression = "\"" + dataFolder + "\" meta [IsParameterQuery=true, Type=\"Text\", IsParameterQueryRequired=true]"
        });
        foreach (var kv in model["queries"]?.AsObject() ?? new JsonObject())
            m.Expressions.Add(new NamedExpression { Name = kv.Key, Kind = ExpressionKind.M, Expression = (string)kv.Value! });
    }

    static string BuildModel(JsonObject model)
    {
        var m = db.Model;
        try
        {
            ClearModel(m);
            AddExpressions(m, model);
            try { m.SaveChanges(); }
            catch (Exception e) { try { m.UndoLocalChanges(); } catch { } throw new Exception("expressions: " + e.Message); }
            var tables = model["tables"]?.AsArray() ?? new JsonArray();
            // pass 1: schemas of the M tables
            foreach (var tn in tables)
            {
                var t = tn!.AsObject();
                if (t["m"] == null) continue;
                var s = new Table { Name = "__schema_" + (string)t["name"]! };
                s.Columns.Add(new DataColumn { Name = "Payload", DataType = DataType.String, SourceColumn = "Payload" });
                s.Partitions.Add(new Partition { Name = s.Name, Source = new MPartitionSource { Expression = Wrap((string)t["m"]!) } });
                m.Tables.Add(s);
            }
            try { m.RequestRefresh(RefreshType.Full); m.SaveChanges(); }
            catch (Exception e)
            {
                try { m.UndoLocalChanges(); } catch { }
                foreach (var ex in m.Expressions) Console.WriteLine("EXPR " + ex.Name + ":\n" + ex.Expression);
                foreach (var tb in m.Tables) foreach (var pa in tb.Partitions) if (pa.Source is MPartitionSource ms) Console.WriteLine("PART " + tb.Name + ":\n" + ms.Expression);
                throw new Exception("schema pass: " + e.Message);
            }
            var schemas = new Dictionary<string, JsonArray>();
            using (var conn = Open(null, null))
                foreach (var tn in tables)
                {
                    var t = tn!.AsObject();
                    if (t["m"] == null) continue;
                    string n = (string)t["name"]!;
                    using var cmd = new AdomdCommand($"EVALUATE '__schema_{n}'", conn);
                    using var r = cmd.ExecuteReader();
                    r.Read();
                    schemas[n] = JsonNode.Parse(r.GetString(0))!.AsArray();
                }
            foreach (var n in schemas.Keys) m.Tables.Remove("__schema_" + n);
            m.SaveChanges();

            // pass 2: the real tables
            foreach (var tn in tables)
            {
                var t = tn!.AsObject();
                string n = (string)t["name"]!;
                var table = new Table { Name = n, IsHidden = (bool?)t["hidden"] ?? false };
                if (t["m"] != null)
                {
                    foreach (var c in schemas[n])
                    {
                        string cn = (string)c!["Name"]!;
                        table.Columns.Add(new DataColumn { Name = cn, SourceColumn = cn, DataType = MapType((string)c["TypeName"]!) });
                    }
                    table.Partitions.Add(new Partition { Name = n, Source = new MPartitionSource { Expression = (string)t["m"]! } });
                }
                else
                {
                    table.Partitions.Add(new Partition { Name = n, Source = new CalculatedPartitionSource { Expression = (string)t["dax"]! } });
                }
                m.Tables.Add(table);
            }
            m.RequestRefresh(RefreshType.Full);
            m.SaveChanges();

            foreach (var cn in model["columns"]?.AsArray() ?? new JsonArray())
            {
                var c = cn!.AsObject();
                var col = new CalculatedColumn { Name = (string)c["name"]!, Expression = (string)c["expr"]! };
                if (c["format"] != null) col.FormatString = (string)c["format"];
                m.Tables[(string)c["table"]!].Columns.Add(col);
            }
            foreach (var mn in model["measures"]?.AsArray() ?? new JsonArray())
            {
                var x = mn!.AsObject();
                var me = new TabularMeasure { Name = (string)x["name"]!, Expression = (string)x["expr"]! };
                if (x["format"] != null) me.FormatString = (string)x["format"];
                m.Tables[(string)x["table"]!].Measures.Add(me);
            }
            foreach (var rn in model["relationships"]?.AsArray() ?? new JsonArray())
            {
                var r = rn!.AsObject();
                var (ft, fc) = Split((string)r["from"]!);
                var (tt, tc) = Split((string)r["to"]!);
                var rel = new SingleColumnRelationship
                {
                    FromColumn = m.Tables[ft].Columns[fc],
                    ToColumn = m.Tables[tt].Columns[tc],
                    IsActive = (bool?)r["active"] ?? true,
                    CrossFilteringBehavior = ((string)r["cross"] ?? "single") == "both" ? CrossFilteringBehavior.BothDirections : CrossFilteringBehavior.OneDirection,
                };
                string card = (string)r["card"] ?? "m1";
                rel.FromCardinality = card == "11" ? RelationshipEndCardinality.One : RelationshipEndCardinality.Many;
                rel.ToCardinality = card == "mm" ? RelationshipEndCardinality.Many : RelationshipEndCardinality.One;
                m.Relationships.Add(rel);
            }
            foreach (var sn in model["sortBy"]?.AsArray() ?? new JsonArray())
            {
                var s = sn!.AsObject();
                var tbl = m.Tables[(string)s["table"]!];
                tbl.Columns[(string)s["column"]!].SortByColumn = tbl.Columns[(string)s["by"]!];
            }
            if (model["dateTable"] != null)
            {
                var (dt, dc) = Split((string)model["dateTable"]!);
                m.Tables[dt].DataCategory = "Time";
                m.Tables[dt].Columns[dc].IsKey = true;
            }
            foreach (var ron in model["roles"]?.AsArray() ?? new JsonArray())
            {
                var ro = ron!.AsObject();
                var role = new ModelRole { Name = (string)ro["name"]!, ModelPermission = ModelPermission.Read };
                foreach (var f in ro["filters"]!.AsObject())
                    role.TablePermissions.Add(new TablePermission { Table = m.Tables[f.Key], FilterExpression = (string)f.Value! });
                m.Roles.Add(role);
            }
            foreach (var gn in model["calcGroups"]?.AsArray() ?? new JsonArray())
            {
                var g = gn!.AsObject();
                m.DiscourageImplicitMeasures = true;
                var gt = new Table
                {
                    Name = (string)g["name"]!,
                    CalculationGroup = new CalculationGroup { Precedence = (int?)g["precedence"] ?? 0 },
                };
                gt.Columns.Add(new DataColumn { Name = (string)g["column"]!, DataType = DataType.String, SourceColumn = "Name" });
                gt.Columns.Add(new DataColumn { Name = "Ordinal", DataType = DataType.Int64, SourceColumn = "Ordinal", IsHidden = true });
                gt.Columns[(string)g["column"]!].SortByColumn = gt.Columns["Ordinal"];
                gt.Partitions.Add(new Partition { Name = (string)g["name"]!, Source = new CalculationGroupSource() });
                int ord = 0;
                foreach (var itn in g["items"]!.AsArray())
                {
                    var it = itn!.AsObject();
                    var ci = new CalculationItem { Name = (string)it["name"]!, Expression = (string)it["expr"]!, Ordinal = ord++ };
                    if (it["format"] != null) ci.FormatStringDefinition = new FormatStringDefinition { Expression = (string)it["format"]! };
                    gt.CalculationGroup.CalculationItems.Add(ci);
                }
                m.Tables.Add(gt);
                m.SaveChanges();
                gt.RequestRefresh(RefreshType.Full);
            }
            m.RequestRefresh(RefreshType.Calculate);
            m.SaveChanges();
            return null;
        }
        catch (Exception e)
        {
            try { m.UndoLocalChanges(); } catch { }
            return Clean(e.Message);
        }
    }

    static (string, string) Split(string qualified)
    {
        int i = qualified.IndexOf('[');
        return (qualified.Substring(0, i).Trim('\''), qualified.Substring(i + 1).TrimEnd(']'));
    }

    static AdomdConnection Open(string roles, string user)
    {
        string cs = $"Data Source=localhost:{port};Catalog={db.Name}";
        if (!string.IsNullOrEmpty(roles)) cs += $";Roles={roles}";
        if (!string.IsNullOrEmpty(user)) cs += $";EffectiveUserName={user}";
        var c = new AdomdConnection(cs);
        c.Open();
        return c;
    }

    // ---------- items ----------
    static JsonNode Val(object v)
    {
        if (v == null || v is DBNull) return null;
        return v switch
        {
            DateTime d => JsonValue.Create(d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            double x => double.IsFinite(x) ? JsonValue.Create(x) : JsonValue.Create(x.ToString(CultureInfo.InvariantCulture)),
            decimal x => JsonValue.Create(x),
            long x => JsonValue.Create(x),
            int x => JsonValue.Create(x),
            bool b => JsonValue.Create(b),
            _ => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture))
        };
    }

    static JsonObject RunDax(string query, string roles, string user)
    {
        using var conn = Open(roles, user);
        using var cmd = new AdomdCommand(query, conn);
        var sw = Stopwatch.StartNew();
        using var r = cmd.ExecuteReader();
        var cols = new JsonArray();
        for (int i = 0; i < r.FieldCount; i++) cols.Add(r.GetName(i));
        var rows = new JsonArray();
        int n = 0;
        while (r.Read())
        {
            n++;
            if (n > 500) continue;
            var row = new JsonArray();
            for (int i = 0; i < r.FieldCount; i++) row.Add(Val(r.IsDBNull(i) ? null : r.GetValue(i)));
            rows.Add(row);
        }
        return new JsonObject { ["cols"] = cols, ["rows"] = rows, ["count"] = n, ["ms"] = sw.ElapsedMilliseconds };
    }

    static JsonObject RunTiming(string query, int repeat)
    {
        var times = new JsonArray();
        for (int k = 0; k < repeat; k++)
        {
            ClearCache();
            using var conn = Open(null, null);
            using var cmd = new AdomdCommand(query, conn);
            var sw = Stopwatch.StartNew();
            using var r = cmd.ExecuteReader();
            int n = 0;
            while (r.Read()) n++;
            times.Add(sw.ElapsedMilliseconds);
        }
        return new JsonObject { ["ms"] = times };
    }

    static void ClearCache()
    {
        string xmla = "<ClearCache xmlns=\"http://schemas.microsoft.com/analysisservices/2003/engine\"><Object><DatabaseID>" + db.ID + "</DatabaseID></Object></ClearCache>";
        srv.Execute(xmla);
    }

    static int mCounter = 0;
    static JsonObject RunM(string expr, int maxRows, bool wholeModel = false)
    {
        var m = db.Model;
        string name = "__m_" + (++mCounter);
        string wrapped =
            "let\n    __R0 = try (" + expr + "\n    ),\n" +
            "    __R = if __R0[HasError] then __R0 else if Value.Is(__R0[Value], type record) then [HasError = false, Value = Record.ToTable(__R0[Value])]\n" +
            "        else if Value.Is(__R0[Value], type list) then [HasError = false, Value = Table.FromColumns({__R0[Value]}, {\"Value\"})] else __R0,\n" +
            "    __Cell = (v) => let x = try v in if x[HasError] then \"Error: \" & x[Error][Message] else\n" +
            "        if v = null then null else if Value.Is(v, type table) then \"[Table]\" else if Value.Is(v, type record) then \"[Record]\"\n" +
            "        else if Value.Is(v, type list) then \"[List]\" else if Value.Is(v, type binary) then \"[Binary]\" else if Value.Is(v, type function) then \"[Function]\" else v,\n" +
            "    __V = if __R[HasError] then [#\"error\" = __R[Error][Message], reason = __R[Error][Reason]]\n" +
            "        else if Value.Is(__R[Value], type table) then\n" +
            "            [schema = Table.ToRecords(Table.Schema(__R[Value])[[Name], [TypeName]]),\n" +
            "             rows = let __F = Table.Buffer(Table.FirstN(__R[Value], " + maxRows + ")), __C = List.Transform(Table.ColumnNames(__F), (c) => let L = Table.Column(__F, c) in List.Transform(List.Positions(L), (i) => let x = try L{i} in if x[HasError] then \"Error: \" & x[Error][Message] else __Cell(x[Value]))) in if List.IsEmpty(__C) then {} else List.Zip(__C),\n" +
            "             count = Table.RowCount(__R[Value])]\n" +
            "        else [value = __Cell(__R[Value])]," +
            "\n    __J0 = try Text.FromBinary(Json.FromValue(__V)),\n    __J = if __J0[HasError] then Text.FromBinary(Json.FromValue([#\"error\" = \"could not serialise the result: \" & __J0[Error][Message]])) else __J0[Value],\n    __Out = #table({\"Idx\", \"Payload\"}, List.Transform({0 .. Number.RoundUp(Text.Length(__J) / 30000) - 1}, (k) => {k, Text.Middle(__J, k * 30000, 30000)}))\nin\n    __Out";
        var t = new Table { Name = name };
        t.Columns.Add(new DataColumn { Name = "Idx", DataType = DataType.Int64, SourceColumn = "Idx" });
        t.Columns.Add(new DataColumn { Name = "Payload", DataType = DataType.String, SourceColumn = "Payload" });
        t.Partitions.Add(new Partition { Name = name, Source = new MPartitionSource { Expression = wrapped } });
        m.Tables.Add(t);
        try
        {
            if (wholeModel) m.RequestRefresh(RefreshType.Full); else t.RequestRefresh(RefreshType.Full);
            m.SaveChanges();
        }
        catch (Exception e)
        {
            try { m.UndoLocalChanges(); } catch { }
            Console.WriteLine("M FAILED:\n" + wrapped);
            return new JsonObject { ["error"] = Clean(e.Message) };
        }
        string payload;
        using (var conn = Open(null, null))
        using (var cmd = new AdomdCommand($"EVALUATE '{name}' ORDER BY '{name}'[Idx]", conn))
        using (var r = cmd.ExecuteReader())
        {
            var sb = new StringBuilder();
            while (r.Read()) if (!r.IsDBNull(1)) sb.Append(r.GetString(1));
            payload = sb.Length == 0 ? "{\"error\":\"no payload\"}" : sb.ToString();
        }
        m.Tables.Remove(name);
        m.SaveChanges();
        var o = JsonNode.Parse(payload)!.AsObject();
        return o;
    }
}
