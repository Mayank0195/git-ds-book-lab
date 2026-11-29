using System;
using System.IO;
using Microsoft.AnalysisServices.Tabular;
using AdomdConnection = Microsoft.AnalysisServices.AdomdClient.AdomdConnection;
using AdomdCommand = Microsoft.AnalysisServices.AdomdClient.AdomdCommand;

// Probe: connect to the Analysis Services engine of Power BI Desktop, add a table
// loaded by Power Query M, a calculated table and a measure, refresh, run DAX.
class Probe
{
    static void Main(string[] args)
    {
        string port = args[0];
        string csv = Path.GetFullPath(args[1]);
        var srv = new Server();
        srv.Connect($"Data Source=localhost:{port}");
        Console.WriteLine($"server version {srv.Version}; databases {srv.Databases.Count}");
        var db = srv.Databases[0];
        var m = db.Model;
        Console.WriteLine($"database {db.Name}; compatibility {db.CompatibilityLevel}; tables {m.Tables.Count}");

        var t = new Table { Name = "Sales" };
        t.Columns.Add(new DataColumn { Name = "Region", DataType = DataType.String, SourceColumn = "Region" });
        t.Columns.Add(new DataColumn { Name = "Amount", DataType = DataType.Double, SourceColumn = "Amount" });
        string mexpr = "let\n    Source = Csv.Document(File.Contents(\"" + csv + "\"), [Delimiter = \",\", Encoding = 65001, QuoteStyle = QuoteStyle.Csv]),\n    Promoted = Table.PromoteHeaders(Source, [PromoteAllScalars = true]),\n    Typed = Table.TransformColumnTypes(Promoted, {{\"Region\", type text}, {\"Amount\", type number}})\nin\n    Typed";
        t.Partitions.Add(new Partition { Name = "Sales", Source = new MPartitionSource { Expression = mexpr } });
        t.Measures.Add(new Measure { Name = "Total Amount", Expression = "SUM ( Sales[Amount] )" });
        m.Tables.Add(t);

        var cal = new Table { Name = "Calendar" };
        cal.Partitions.Add(new Partition { Name = "Calendar", Source = new CalculatedPartitionSource { Expression = "CALENDAR ( DATE ( 2025, 1, 1 ), DATE ( 2025, 1, 31 ) )" } });
        m.Tables.Add(cal);

        m.RequestRefresh(RefreshType.Full);
        try { m.SaveChanges(); Console.WriteLine("model saved and refreshed"); }
        catch (Exception e) { Console.WriteLine("SAVE ERROR: " + e.Message); }

        using var conn = new AdomdConnection($"Data Source=localhost:{port};Catalog={db.Name}");
        conn.Open();
        foreach (var q in new[] {
            "EVALUATE ROW ( \"two\", 1 + 1 )",
            "EVALUATE SUMMARIZECOLUMNS ( Sales[Region], \"Total\", [Total Amount] ) ORDER BY Sales[Region]",
            "EVALUATE ROW ( \"days\", COUNTROWS ( 'Calendar' ) )",
            "EVALUATE ROW ( \"div\", DIVIDE ( 1, 0 ), \"bad\", 1 / 0 )" })
        {
            Console.WriteLine("QUERY " + q);
            try
            {
                using var cmd = new AdomdCommand(q, conn);
                using var r = cmd.ExecuteReader();
                var cols = new string[r.FieldCount];
                for (int i = 0; i < r.FieldCount; i++) cols[i] = r.GetName(i);
                Console.WriteLine("  " + string.Join(" | ", cols));
                while (r.Read())
                {
                    var vals = new string[r.FieldCount];
                    for (int i = 0; i < r.FieldCount; i++) vals[i] = r.IsDBNull(i) ? "(blank)" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                    Console.WriteLine("  " + string.Join(" | ", vals));
                }
            }
            catch (Exception e) { Console.WriteLine("  ERROR: " + e.Message); }
        }
    }
}
