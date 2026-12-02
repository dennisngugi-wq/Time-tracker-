using System.Text;
using System.Text.RegularExpressions;

namespace Prs.Api.Services;

/// <summary>
/// Reads the rows out of SQL "INSERT INTO table (a, b) VALUES (1, 'x'), (2, 'y');" text so a .sql file can be
/// uploaded like a spreadsheet. The SQL is only READ as data: it is never executed against the database.
/// </summary>
public static class SqlInsertReader
{
    private static readonly Regex Insert = new(@"INSERT\s+(?:IGNORE\s+)?INTO\s+[^\s(]+\s*\(([^)]*)\)\s*VALUES", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<Dictionary<string, string>> Parse(string sql)
    {
        var rows = new List<Dictionary<string, string>>();
        sql = Regex.Replace(sql, @"--[^\r\n]*", ""); // line comments
        sql = Regex.Replace(sql, @"/\*.*?\*/", "", RegexOptions.Singleline);
        foreach (Match m in Insert.Matches(sql))
        {
            var cols = m.Groups[1].Value.Split(',').Select(c => SheetReader.Norm(c.Trim().Trim('`', '"', '[', ']', '\''))).ToList();
            var i = m.Index + m.Length;
            while (i < sql.Length)
            {
                while (i < sql.Length && (char.IsWhiteSpace(sql[i]) || sql[i] == ',')) i++;
                if (i >= sql.Length || sql[i] != '(') break;
                var (values, next) = ReadTuple(sql, i + 1);
                i = next;
                var d = new Dictionary<string, string>();
                for (var c = 0; c < cols.Count; c++) d[cols[c]] = c < values.Count ? values[c] : "";
                rows.Add(d);
                if (rows.Count > 100_000) throw new InvalidOperationException("Too many rows in the SQL file.");
            }
        }
        if (rows.Count == 0) throw new InvalidOperationException("No INSERT INTO ... (columns) VALUES (...) statements found in the SQL file.");
        return rows;
    }

    private static (List<string> Values, int Next) ReadTuple(string s, int i)
    {
        var values = new List<string>(); var cur = new StringBuilder(); var quoted = false; var wasQuoted = false;
        void Flush()
        {
            var t = cur.ToString();
            values.Add(!wasQuoted && t.Trim().Equals("NULL", StringComparison.OrdinalIgnoreCase) ? "" : wasQuoted ? t : t.Trim());
            cur.Clear(); wasQuoted = false;
        }
        for (; i < s.Length; i++)
        {
            var ch = s[i];
            if (quoted)
            {
                if (ch == '\'' && i + 1 < s.Length && s[i + 1] == '\'') { cur.Append('\''); i++; }
                else if (ch == '\\' && i + 1 < s.Length) { cur.Append(s[++i]); }
                else if (ch == '\'') quoted = false;
                else cur.Append(ch);
            }
            else if (ch == '\'') { quoted = true; wasQuoted = true; cur.Clear(); }
            else if (ch == ',') Flush();
            else if (ch == ')') { Flush(); return (values, i + 1); }
            else if (!(wasQuoted && char.IsWhiteSpace(ch))) cur.Append(ch);
        }
        throw new InvalidOperationException("The SQL file ends in the middle of a VALUES list.");
    }
}
