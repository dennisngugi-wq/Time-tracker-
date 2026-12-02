using System.Text;
using ClosedXML.Excel;
using Prs.Api.Auth;

namespace Prs.Api.Endpoints;

/// <summary>Sample files for the import screens: the exact columns, one example row, as Excel, CSV or SQL.</summary>
public static class ImportSampleEndpoints
{
    public record SampleColumn(string Name, string? Example);
    public record SampleRequest(string Format, string? Table, string? FileName, List<SampleColumn> Columns);

    public static void MapImportSamples(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/import/sample", (SampleRequest req) =>
        {
            var cols = (req.Columns ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).Take(60).ToList();
            if (cols.Count == 0) return Results.BadRequest();
            var table = new string((req.Table ?? "employees").Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray());
            if (table.Length == 0) table = "data";
            var stem = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(req.FileName) ? table + "-sample" : req.FileName);
            switch ((req.Format ?? "").ToLowerInvariant())
            {
                case "xlsx":
                {
                    using var wb = new XLWorkbook();
                    var ws = wb.AddWorksheet("Import");
                    for (var i = 0; i < cols.Count; i++)
                    {
                        var h = ws.Cell(1, i + 1); h.Value = cols[i].Name;
                        h.Style.Font.Bold = true; h.Style.Font.FontColor = XLColor.White; h.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B3B6B");
                        ws.Cell(2, i + 1).Value = cols[i].Example ?? "";
                        ws.Cell(2, i + 1).Style.NumberFormat.Format = "@"; // keep IDs like 0001 as text
                    }
                    ws.SheetView.FreezeRows(1);
                    ws.Columns().AdjustToContents();
                    using var ms = new MemoryStream(); wb.SaveAs(ms);
                    return Results.File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", stem + ".xlsx");
                }
                case "sql":
                {
                    string Q(string? v) => string.IsNullOrEmpty(v) ? "NULL" : "'" + v.Replace("'", "''") + "'";
                    var sb = new StringBuilder();
                    sb.AppendLine($"-- Sample for importing into {table}. Replace the example row with your data, one (...) line per row.");
                    sb.AppendLine("-- The file is only read as data; it is not run against the database.");
                    sb.AppendLine($"INSERT INTO {table} ({string.Join(", ", cols.Select(c => c.Name))}) VALUES");
                    sb.AppendLine($"  ({string.Join(", ", cols.Select(c => Q(c.Example)))});");
                    return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "application/sql", stem + ".sql");
                }
                default:
                {
                    string C(string? v) { v ??= ""; return v.IndexOfAny([',', '"', '\n']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v; }
                    var csv = string.Join(",", cols.Select(c => C(c.Name))) + "\n" + string.Join(",", cols.Select(c => C(c.Example))) + "\n";
                    return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv", stem + ".csv");
                }
            }
        }).RequireAuthorization(Policies.SignedIn).WithTags("Import").DisableAntiforgery();
    }
}
