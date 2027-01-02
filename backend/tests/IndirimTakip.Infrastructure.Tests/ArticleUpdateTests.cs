using IndirimTakip.Infrastructure.Articles;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IndirimTakip.Infrastructure.Tests;

/// <summary>Its own database (TEST_DB's name + "_articles"), for the reason given at <see cref="RateLimitDatabase"/>.</summary>
public sealed class ArticleDatabase : IAsyncLifetime
{
    public string? ConnectionString { get; } = Derive(Environment.GetEnvironmentVariable("TEST_DB"));

    private static string? Derive(string? testDb)
    {
        if (string.IsNullOrEmpty(testDb))
            return null;
        var builder = new NpgsqlConnectionStringBuilder(testDb);
        builder.Database += "_articles";
        return builder.ConnectionString;
    }

    public AppDbContext Context() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(ConnectionString))
        {
            if (Environment.GetEnvironmentVariable("CI") == "true")
                throw new InvalidOperationException("TEST_DB isn't set in CI; the database tests can't run.");
            return;
        }

        var name = new NpgsqlConnectionStringBuilder(ConnectionString).Database ?? string.Empty;
        if (!name.Contains("test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"TEST_DB points at '{name}'; the name must contain 'test'.");

        await using var db = Context();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

/// <summary>
/// The updated date goes to search engines (sitemap lastmod, dateModified), so it has to mean a real change.
/// </summary>
public class ArticleUpdateTests(ArticleDatabase database) : IClassFixture<ArticleDatabase>
{
    private static UpdateArticleRequest Body(string body, DateTimeOffset? updatedAt = null) =>
        new(null, null, body, null, updatedAt);

    [DatabaseFact]
    public async Task Only_a_real_change_stamps_the_updated_date()
    {
        await using (var db = database.Context())
            await new ArticleService(db).CreateAsync(new CreateArticleRequest("Title", "stamped", "Summary", "<p>Old.</p>", null));

        await using (var db = database.Context())
            Assert.Null((await new ArticleService(db).UpdateAsync("stamped", Body("<p>Old.</p>")))!.UpdatedAt);

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        await using (var db = database.Context())
            await new ArticleService(db).UpdateAsync("stamped", Body("<p>New.</p>"));

        await using var read = database.Context();
        var service = new ArticleService(read);
        var article = await service.GetBySlugAsync("stamped");
        Assert.InRange(article!.UpdatedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));
        // The list feeds the sitemap.
        Assert.Equal(article.UpdatedAt, Assert.Single(await service.GetPublishedArticlesAsync(), a => a.Slug == "stamped").UpdatedAt);
    }

    [DatabaseFact]
    public async Task A_given_date_is_kept_so_a_typo_fix_is_not_news()
    {
        await using var db = database.Context();
        var service = new ArticleService(db);
        await service.CreateAsync(new CreateArticleRequest("Title", "typo", "Summary", "<p>Teh text.</p>", null));

        // Not UTC on purpose: Postgres refuses any other offset.
        var given = new DateTimeOffset(2026, 11, 9, 20, 0, 0, TimeSpan.FromHours(-5));
        var result = await service.UpdateAsync("typo", Body("<p>The text.</p>", given));

        Assert.Equal(new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero), result!.UpdatedAt);
    }
}
