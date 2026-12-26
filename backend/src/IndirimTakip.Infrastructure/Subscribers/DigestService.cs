using System.Text;
using IndirimTakip.Infrastructure.Deals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace IndirimTakip.Infrastructure.Subscribers;

public record DigestResult(int DealCount, int SubscriberCount, int PendingCount = 0);

// NOT a personal product alert: a general summary of the biggest discounts the
// scheduled scrapes found, sent with the same content to every confirmed
// subscriber. Only the unsubscribe link is personal (their own token).
public class DigestService(
    AppDbContext db,
    DealsQueryService dealsQuery,
    IEmailSender emailSender,
    IConfiguration configuration,
    ILogger<DigestService> logger)
{
    /// <summary>
    /// The sender's physical postal address from Newsletter:PostalAddress, on one
    /// line, or null when none is configured. Nothing is ever filled in for it.
    /// </summary>
    public static string? PostalAddressFrom(IConfiguration configuration)
    {
        var raw = configuration["Newsletter:PostalAddress"];
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var parts = raw.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(", ", parts);
    }

    private const int FeaturedDealCount = 6;

    // The email provider's free tier has a daily quota SHARED between the
    // digest and transactional mail (confirmation, price alert, watchlist
    // recovery). The digest is deliberately capped so it can't eat the whole
    // quota and block a new subscriber's confirmation; the rest pick up the next
    // day where it left off (thanks to LastDigestSentAt).
    private const int DefaultDailyQuota = 200;

    public async Task<DigestResult> SendDigestAsync(string unsubscribeBaseUrl, CancellationToken cancellationToken = default)
    {
        // The footer prints the sender's postal address when one is set
        // (Newsletter:PostalAddress), but it is no longer required. Until
        // 2026-10-05 the digest refused to send without one, because CAN-SPAM asks
        // US commercial email for a physical address. That day the site owner,
        // told the rule and its risk, chose to send like the Turkish site does,
        // without one, and to revisit if the mail ever starts to read as spam.
        // UK rules (PECR) don't require an address in each email. Setting the
        // address later needs no code change.
        var postalAddress = PostalAddressFrom(configuration);

        var intervalDays = configuration.GetValue("Digest:IntervalDays", 7);
        var dailyQuota = configuration.GetValue("Digest:DailyQuota", DefaultDailyQuota);
        var now = DateTimeOffset.UtcNow;
        var dueBefore = now.AddDays(-intervalDays);

        // Who is due this round: confirmed, not unsubscribed, and not yet mailed
        // in this digest period.
        var pendingQuery = db.Subscribers
            .Where(s => s.IsConfirmed && s.UnsubscribedAt == null)
            .Where(s => s.LastDigestSentAt == null || s.LastDigestSentAt < dueBefore);

        var pendingCount = await pendingQuery.CountAsync(cancellationToken);
        if (pendingCount == 0)
            return new DigestResult(0, 0);

        // Today's digest sends are counted from the subscribers' own timestamps:
        // no separate counter table, and unaffected by restarts.
        var todayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var sentToday = await db.Subscribers
            .CountAsync(s => s.LastDigestSentAt >= todayStart, cancellationToken);

        var remainingQuota = dailyQuota - sentToday;
        if (remainingQuota <= 0)
            return new DigestResult(0, 0, pendingCount);

        var deals = await FeaturedDealsAsync(cancellationToken);

        // With no real discount to show, send nothing rather than an empty or
        // pointless email.
        if (deals.Count == 0)
            return new DigestResult(0, 0, pendingCount);

        var subscribers = await pendingQuery
            .OrderBy(s => s.LastDigestSentAt == null ? 0 : 1).ThenBy(s => s.Id)
            .Take(remainingQuota)
            .ToListAsync(cancellationToken);

        var frontendBaseUrl = configuration["FrontendBaseUrl"] ?? EmailTemplate.ProductionFrontendUrl;
        var dealsHtml = BuildDealGridHtml(deals, frontendBaseUrl);

        // Each send has its own try/catch: one recipient failing (a temporary
        // provider error, say) mustn't mean nobody else on the list gets that
        // week's digest.
        var sentCount = 0;
        foreach (var subscriber in subscribers)
        {
            var unsubscribeUrl = $"{unsubscribeBaseUrl}/api/subscribe/unsubscribe/{subscriber.Token}";
            var html = BuildDigestHtml(dealsHtml, deals.Count, unsubscribeUrl, frontendBaseUrl, postalAddress);
            try
            {
                await emailSender.SendAsync(subscriber.Email, "WheyProof: this week's top price drops", html, cancellationToken);
                // Stamped only when the send REALLY worked; a subscriber that
                // failed gets queued again next round.
                subscriber.LastDigestSentAt = now;
                sentCount++;
            }
            catch (Exception ex)
            {
                // Keep looping even if one subscriber's send fails. The id, not the
                // address, goes to the log, so a failing provider is visible.
                logger.LogWarning(ex, "Digest send failed for subscriber {SubscriberId}; it is retried next round.", subscriber.Id);
            }
        }

        if (sentCount > 0)
            await db.SaveChangesAsync(cancellationToken);

        return new DigestResult(deals.Count, sentCount, pendingCount - sentCount);
    }

    /// <summary>
    /// This week's digest exactly as a subscriber would get it, for review in the
    /// admin panel. Nothing is sent and nothing is stamped. Null when there is no
    /// real discount to feature, which is also when a send would skip the round.
    /// </summary>
    public async Task<string?> BuildPreviewAsync(CancellationToken cancellationToken = default)
    {
        var deals = await FeaturedDealsAsync(cancellationToken);
        if (deals.Count == 0)
            return null;

        var frontendBaseUrl = configuration["FrontendBaseUrl"] ?? EmailTemplate.ProductionFrontendUrl;
        return BuildDigestHtml(
            BuildDealGridHtml(deals, frontendBaseUrl), deals.Count, "#preview-unsubscribe", frontendBaseUrl, PostalAddressFrom(configuration));
    }

    // One query for both the send and the preview, so the preview can't drift
    // from what subscribers receive. It reads every real discount, not the first
    // six: those can all be one brand's (see FeaturedDeals).
    private async Task<IReadOnlyList<DealDto>> FeaturedDealsAsync(CancellationToken cancellationToken)
    {
        var deals = await dealsQuery.GetDealsAsync(
            referenceWindowDays: 30, brands: null, categories: null, sellers: null, search: null,
            minPrice: null, maxPrice: null, onlyDiscounted: true, onlyStoreDiscounted: false,
            sortBy: null, page: 1, pageSize: 1000, cancellationToken);
        return FeaturedDeals.Pick(deals.Items, FeaturedDealCount);
    }

    private static string BuildDealGridHtml(IReadOnlyList<DealDto> deals, string frontendBaseUrl)
    {
        var html = new StringBuilder();

        for (var index = 0; index < deals.Count; index += 2)
        {
            html.Append("<tr>");
            html.Append(BuildDealCardHtml(deals[index], frontendBaseUrl, isLeftColumn: true));

            if (index + 1 < deals.Count)
                html.Append(BuildDealCardHtml(deals[index + 1], frontendBaseUrl, isLeftColumn: false));
            else
                html.Append("<td class=\"product-cell\" width=\"50%\" style=\"width:50%;\"></td>");

            html.Append("</tr>");
        }

        return html.ToString();
    }

    private static string BuildDealCardHtml(DealDto deal, string frontendBaseUrl, bool isLeftColumn)
    {
        var productUrl = $"{frontendBaseUrl.TrimEnd('/')}/product/{deal.ProductId}";
        var imageHtml = deal.ImageUrl is not null
            ? $"""<img class="product-image" src="{EmailTemplate.Encode(deal.ImageUrl)}" alt="" width="96" height="96" style="display:block;width:96px;height:96px;object-fit:contain;background:#ffffff;" />"""
            : """<div class="product-image" style="width:96px;height:96px;background:#f7f8fc;"></div>""";
        var referencePrice = EmailTemplate.Price(deal.ReferencePrice);
        var currentPrice = EmailTemplate.Price(deal.CurrentPrice);
        var discountPercent = Math.Round(deal.DiscountPercent);
        var rightBorder = isLeftColumn ? "border-right:1px solid #e4e6ef;" : string.Empty;

        return $"""
            <td class="product-cell" width="50%" valign="top" style="width:50%;padding:0;{rightBorder}border-bottom:1px solid #e4e6ef;">
              <table class="product-card" role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="min-height:190px;">
                <tr>
                  <td class="email-pad" valign="top" style="padding:22px 18px;">
                    <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
                      <tr>
                        <td width="102" valign="top"><a href="{EmailTemplate.Encode(productUrl)}" style="text-decoration:none;">{imageHtml}</a></td>
                        <td valign="top" style="padding-left:12px;font-family:Arial,Helvetica,sans-serif;">
                          <a href="{EmailTemplate.Encode(productUrl)}" style="display:block;color:#171a2e;text-decoration:none;font-size:13px;font-weight:800;line-height:1.35;">{EmailTemplate.Encode(deal.ProductName)}</a>
                          <div style="margin-top:4px;color:#70768a;font-size:11px;font-weight:700;line-height:16px;text-transform:uppercase;">{EmailTemplate.Encode(deal.BrandName)}</div>
                          <div style="margin-top:14px;color:#70768a;text-decoration:line-through;font-size:11px;line-height:16px;">{referencePrice}</div>
                          <div style="margin-top:2px;color:#168453;font-size:17px;font-weight:800;line-height:22px;white-space:nowrap;">{currentPrice}</div>
                          <div style="display:inline-block;margin-top:6px;background:#dff7e8;color:#168453;font-size:11px;font-weight:800;line-height:16px;padding:3px 8px;border-radius:6px;">-{discountPercent}%</div>
                        </td>
                      </tr>
                    </table>
                  </td>
                </tr>
              </table>
            </td>
            """;
    }

    // A <table> layout for deal cards on purpose: across email clients (especially
    // multi-column layouts with an image beside text) tables are the most
    // reliable, not flex or grid.
    // THE COUNT COMES FROM THE DEALS ACTUALLY SHOWN. The copy used to say "6 real
    // price drops" as fixed text; the first preview showed 4 cards under it,
    // because only 4 products had a real discount that week. A number the email
    // doesn't back up is exactly the kind of claim this site exists to expose.
    internal static string BuildDigestHtml(string dealsHtml, int dealCount, string unsubscribeUrl, string frontendBaseUrl, string? postalAddress)
    {
        var dropsText = dealCount == 1 ? "1 real price drop" : $"{dealCount} real price drops";
        var sender = postalAddress is null ? "WheyProof" : $"WheyProof &middot; {EmailTemplate.Encode(postalAddress)}";
        var tagImageUrl = EmailTemplate.AssetUrl(frontendBaseUrl, "weekly-price-tag.png");
        var shieldIconUrl = EmailTemplate.AssetUrl(frontendBaseUrl, "trust-shield.png");

        var content = $"""
            <table class="email-shell" role="presentation" width="600" cellpadding="0" cellspacing="0" border="0" bgcolor="#ffffff" style="width:600px;max-width:600px;background:#ffffff;border:1px solid #e4e6ef;border-radius:16px;overflow:hidden;box-shadow:0 16px 44px rgba(20,24,48,.10);">
              {EmailTemplate.BrandHeaderDark(frontendBaseUrl)}
              <tr>
                <td bgcolor="#0e1122" style="padding:20px 38px 34px;border-bottom:4px solid #6556e8;">
                  <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
                    <tr>
                      <td class="mobile-block mobile-center" width="68%" valign="middle" style="width:68%;font-family:Arial,Helvetica,sans-serif;">
                        <h1 class="email-title" style="margin:0;color:#ffffff;font-size:34px;font-weight:800;line-height:1.1;letter-spacing:-1px;">Your weekly price summary</h1>
                        <p style="margin:12px 0 0;color:#c7cbe0;font-size:14px;line-height:21px;">{dropsText} that stood out against the last 30 days</p>
                      </td>
                      <td class="mobile-hide" width="32%" align="right" valign="middle" style="width:32%;padding-left:12px;">
                        <img src="{EmailTemplate.Encode(tagImageUrl)}" width="150" height="113" alt="" style="display:block;width:150px;height:113px;object-fit:cover;">
                      </td>
                    </tr>
                  </table>
                </td>
              </tr>
              <tr>
                <td bgcolor="#ffffff" style="padding:0;">
                  <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
                    {dealsHtml}
                  </table>
                </td>
              </tr>
              <tr>
                <td class="email-pad" align="center" bgcolor="#ffffff" style="padding:28px 38px 20px;">
                  <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
                    <tr>
                      <td align="center">{EmailTemplate.FullWidthButton(frontendBaseUrl, "See all deals")}</td>
                    </tr>
                    <tr>
                      <td style="padding-top:22px;">
                        <table role="presentation" cellpadding="0" cellspacing="0" border="0" align="center">
                          <tr>
                            <td width="34" valign="middle"><img src="{EmailTemplate.Encode(shieldIconUrl)}" width="30" height="30" alt="" style="display:block;width:30px;height:30px;"></td>
                            <td valign="middle" style="padding-left:8px;font-family:Arial,Helvetica,sans-serif;color:#60667a;font-size:11px;line-height:16px;text-align:left;">Prices are collected automatically from brands'<br class="mobile-hide"> and retailers' own websites.</td>
                          </tr>
                        </table>
                      </td>
                    </tr>
                    <tr>
                      <td align="center" style="padding-top:18px;border-top:1px solid #e5e0ff;font-family:Arial,Helvetica,sans-serif;font-size:11px;line-height:17px;color:#60667a;">
                        You're receiving this because you subscribed at wheyproof.com.<br>
                        {sender}<br>
                        <a href="{EmailTemplate.Encode(unsubscribeUrl)}" style="color:#6556e8;text-decoration:underline;">Unsubscribe</a>
                      </td>
                    </tr>
                  </table>
                </td>
              </tr>
            </table>
            """;

        return EmailTemplate.Document(
            $"{dropsText} that stood out against the last 30 days of prices.",
            content);
    }
}
