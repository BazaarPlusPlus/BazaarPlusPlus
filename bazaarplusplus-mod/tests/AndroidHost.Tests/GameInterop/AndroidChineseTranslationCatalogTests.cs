using BazaarPlusPlus.Android.GameInterop;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidChineseTranslationCatalogTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string Database => Path.Combine(_directory.FullName, "zh-CN.bytes");

    [Fact]
    public void Looks_up_the_exact_utf8_source_by_lowercase_md5()
    {
        Write("咖啡");
        Assert.Equal("咖啡", Resolve("Café"));
        Assert.Null(Resolve("café"));
        Assert.Null(Resolve(" Café "));
        Assert.Null(Resolve(null));
        Assert.Null(Resolve(" "));
    }

    [Fact]
    public void A_missing_or_invalid_file_degrades_until_the_catalog_arrives()
    {
        Assert.Null(Resolve("Café"));
        Assert.False(File.Exists(Database));
        File.WriteAllText(Database, "invalid");
        Assert.Null(Resolve("Café"));
        File.Delete(Database);
        Write("咖啡");
        Assert.Equal("咖啡", Resolve("Café"));
        File.Delete(Database);
        Assert.Null(Resolve("Café"));
    }

    [Fact]
    public void Caches_hits_and_misses_until_the_file_changes()
    {
        Write("咖啡");
        var timestamp = File.GetLastWriteTimeUtc(Database);
        Assert.Equal("咖啡", Resolve("Café"));
        Assert.Null(Resolve("Lighter"));

        Write("新名", "打火机");
        File.SetLastWriteTimeUtc(Database, timestamp);
        Assert.Equal("咖啡", Resolve("Café"));
        Assert.Null(Resolve("Lighter"));

        File.SetLastWriteTimeUtc(Database, timestamp.AddMinutes(1));
        Assert.Equal("新名", Resolve("Café"));
        Assert.Equal("打火机", Resolve("Lighter"));
    }

    [Fact]
    public void Reset_drops_cached_titles_even_with_an_unchanged_file_timestamp()
    {
        Write("咖啡");
        var timestamp = File.GetLastWriteTimeUtc(Database);
        Assert.Equal("咖啡", Resolve("Café"));
        Write("  ");
        File.SetLastWriteTimeUtc(Database, timestamp);
        AndroidChineseTranslationCatalog.Reset();
        Assert.Null(Resolve("Café"));
    }

    public void Dispose()
    {
        AndroidChineseTranslationCatalog.Reset();
        _directory.Delete(true);
    }

    private string? Resolve(string? source) =>
        AndroidChineseTranslationCatalog.TryResolve(source, Database);

    private void Write(string cafe, string? lighter = null)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()
        );
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS translation (hash TEXT PRIMARY KEY, text TEXT);
            INSERT OR REPLACE INTO translation VALUES ('4655bd14eebfaf444e5b33d6851dbbd0', $cafe);
            INSERT OR REPLACE INTO translation SELECT '59ec2623a8ed6db5357f9ab3eeec3dab', $lighter
                WHERE $lighter IS NOT NULL;
            """;
        command.Parameters.AddWithValue("$cafe", cafe);
        command.Parameters.AddWithValue("$lighter", (object?)lighter ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
