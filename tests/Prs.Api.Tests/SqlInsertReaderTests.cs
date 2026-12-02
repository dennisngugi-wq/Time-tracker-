using Prs.Api.Services;
using Xunit;

namespace Prs.Api.Tests;

public class SqlInsertReaderTests
{
    [Fact]
    public void Reads_multi_row_inserts_with_quotes_nulls_and_comments()
    {
        var rows = SqlInsertReader.Parse("""
            -- sample
            INSERT INTO employees (code, full_name, email) VALUES
              ('NBO1', 'Jane O''Neil', NULL),
              ('NBO2', 'Joe, Jr.', 'joe@x.com');
            """);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Jane O'Neil", rows[0]["full_name"]);
        Assert.Equal("", rows[0]["email"]);
        Assert.Equal("Joe, Jr.", rows[1]["full_name"]);
        Assert.Equal("joe@x.com", rows[1]["email"]);
    }

    [Fact]
    public void Rejects_text_without_inserts() =>
        Assert.Throws<InvalidOperationException>(() => SqlInsertReader.Parse("SELECT 1;"));
}
