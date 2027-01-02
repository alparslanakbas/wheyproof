using IndirimTakip.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace IndirimTakip.Infrastructure.Articles;

public record CreateArticleRequest(string Title, string Slug, string Summary, string Body, string? CoverImageUrl);

// For editing an existing article (e.g. expanding it). Slug/PublishedAt don't
// change; only the content fields can be updated. A change stamps UpdatedAt with
// the current time; send UpdatedAt to keep the old date (a typo fix is not news).
public record UpdateArticleRequest(string? Title, string? Summary, string? Body, string? CoverImageUrl, DateTimeOffset? UpdatedAt = null);

public class ArticleService(AppDbContext db)
{
    public async Task<IReadOnlyList<ArticleSummaryDto>> GetPublishedArticlesAsync(CancellationToken cancellationToken = default)
    {
        return await db.Articles
            .Where(a => a.IsPublished)
            .OrderByDescending(a => a.PublishedAt)
            .Select(a => new ArticleSummaryDto(a.Id, a.Title, a.Slug, a.Summary, a.CoverImageUrl, a.PublishedAt, a.UpdatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<ArticleDto?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        var article = await db.Articles.FirstOrDefaultAsync(a => a.Slug == slug && a.IsPublished, cancellationToken);
        if (article is null)
            return null;

        return ToDto(article);
    }

    public async Task<ArticleDto?> CreateAsync(CreateArticleRequest request, CancellationToken cancellationToken = default)
    {
        var slugTaken = await db.Articles.AnyAsync(a => a.Slug == request.Slug, cancellationToken);
        if (slugTaken)
            return null;

        var article = new Article
        {
            Title = request.Title,
            Slug = request.Slug,
            Summary = request.Summary,
            Body = request.Body,
            CoverImageUrl = request.CoverImageUrl,
            PublishedAt = DateTimeOffset.UtcNow,
            IsPublished = true,
        };
        db.Articles.Add(article);
        await db.SaveChangesAsync(cancellationToken);

        return ToDto(article);
    }

    public async Task<ArticleDto?> UpdateAsync(string slug, UpdateArticleRequest request, CancellationToken cancellationToken = default)
    {
        var article = await db.Articles.FirstOrDefaultAsync(a => a.Slug == slug, cancellationToken);
        if (article is null)
            return null;

        if (request.Title is not null) article.Title = request.Title;
        if (request.Summary is not null) article.Summary = request.Summary;
        if (request.Body is not null) article.Body = request.Body;
        if (request.CoverImageUrl is not null) article.CoverImageUrl = request.CoverImageUrl;

        // Sending the same text again is not an update: the entry stays unmodified.
        if (request.UpdatedAt is { } updatedAt)
            article.UpdatedAt = updatedAt.ToUniversalTime();
        else if (db.Entry(article).State == EntityState.Modified)
            article.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        return ToDto(article);
    }

    private static ArticleDto ToDto(Article a) =>
        new(a.Id, a.Title, a.Slug, a.Summary, a.Body, a.CoverImageUrl, a.PublishedAt, a.UpdatedAt);
}
