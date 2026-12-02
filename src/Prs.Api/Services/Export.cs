using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace Prs.Api.Services;

public static class Export
{
    public static bool IsExport(string? format) => format is "csv" or "xlsx";

    public static IResult File(string name, string[] headers, IEnumerable<object?[]> rows, string format)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        if (format == "xlsx")
        {
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet(name.Length > 31 ? name[..31] : name);
            for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
            var header = ws.Range(1, 1, 1, headers.Length);
            header.Style.Font.Bold = true;
            header.Style.Font.FontColor = XLColor.White;
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A8A");
            var r = 2;
            foreach (var row in rows)
            {
                for (var c = 0; c < row.Length; c++)
                {
                    var cell = ws.Cell(r, c + 1);
                    switch (row[c])
                    {
                        case null: break;
                        case double d: cell.Value = d; break;
                        case int i: cell.Value = i; break;
                        case DateOnly dt: cell.Value = dt.ToDateTime(TimeOnly.MinValue); cell.Style.DateFormat.Format = "dd/mm/yyyy"; break;
                        case TimeOnly t: cell.Value = t.ToString("HH:mm"); break;
                        case DateTime dtm: cell.Value = dtm; cell.Style.DateFormat.Format = "dd/mm/yyyy hh:mm"; break;
                        default: cell.Value = row[c]!.ToString(); break;
                    }
                }
                r++;
            }
            ws.SheetView.FreezeRows(1);
            ws.Range(1, 1, Math.Max(r - 1, 1), headers.Length).SetAutoFilter();
            ws.Columns().AdjustToContents(1, Math.Min(r, 500), 8, 60);
            var ms = new MemoryStream();
            wb.SaveAs(ms);
            return Results.File(ms.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{name}-{stamp}.xlsx");
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', headers.Select(Csv)));
        foreach (var row in rows) sb.AppendLine(string.Join(',', row.Select(v => Csv(Format(v)))));
        // BOM so Excel opens UTF-8 names correctly
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv", $"{name}-{stamp}.csv");
    }

    private static string Format(object? v) => v switch
    {
        null => "",
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd"),
        TimeOnly t => t.ToString("HH:mm"),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm"),
        _ => v.ToString() ?? "",
    };

    private static string Csv(string s)
    {
        // Neutralise spreadsheet formula injection
        if (s.Length > 0 && "=+-@".Contains(s[0]) && !double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
            s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }
}

/// <summary>Reads uploaded CSV or XLSX into rows of header->value.</summary>
public static class SheetReader
{
    public static async Task<List<Dictionary<string, string>>> ReadAsync(IFormFile file)
    {
        var rows = new List<Dictionary<string, string>>();
        if (file.Length > 10 * 1024 * 1024) throw new InvalidOperationException("File is larger than 10 MB.");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext == ".xlsx")
        {
            using var s = file.OpenReadStream();
            using var wb = new XLWorkbook(s);
            var ws = wb.Worksheets.First();
            var used = ws.RangeUsed();
            if (used is null) return rows;
            var headers = used.FirstRow().Cells().Select(c => Norm(c.GetString())).ToList();
            foreach (var row in used.RowsUsed().Skip(1))
            {
                var d = new Dictionary<string, string>();
                for (var i = 0; i < headers.Count; i++)
                {
                    var cell = row.Cell(i + 1);
                    d[headers[i]] = cell.DataType == XLDataType.DateTime
                        ? cell.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss")
                        : cell.GetFormattedString().Trim();
                }
                rows.Add(d);
            }
            return rows;
        }
        if (ext == ".sql")
        {
            using var sr = new StreamReader(file.OpenReadStream());
            return SqlInsertReader.Parse(await sr.ReadToEndAsync());
        }
        if (ext != ".csv") throw new InvalidOperationException("Upload an .xlsx, .csv or .sql file.");
        using var reader = new StreamReader(file.OpenReadStream());
        var text = await reader.ReadToEndAsync();
        var lines = ParseCsv(text);
        if (lines.Count == 0) return rows;
        var hs = lines[0].Select(Norm).ToList();
        foreach (var line in lines.Skip(1).Where(l => l.Any(v => v.Length > 0)))
        {
            var d = new Dictionary<string, string>();
            for (var i = 0; i < hs.Count; i++) d[hs[i]] = i < line.Count ? line[i].Trim() : "";
            rows.Add(d);
        }
        return rows;
    }

    internal static string Norm(string h) => h.Trim().ToLowerInvariant().Replace(' ', '_');

    private static List<List<string>> ParseCsv(string text)
    {
        var result = new List<List<string>>();
        var row = new List<string>(); var cur = new StringBuilder(); var q = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (q)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                else if (ch == '"') q = false;
                else cur.Append(ch);
            }
            else if (ch == '"') q = true;
            else if (ch == ',') { row.Add(cur.ToString()); cur.Clear(); }
            else if (ch == '\n') { row.Add(cur.ToString().TrimEnd('\r')); cur.Clear(); result.Add(row); row = []; }
            else if (ch != '﻿') cur.Append(ch);
        }
        if (cur.Length > 0 || row.Count > 0) { row.Add(cur.ToString().TrimEnd('\r')); result.Add(row); }
        return result;
    }
}
