using Dai_Lete.Models;
using Dai_Lete.Repositories;
using Dapper;

namespace Dai_Lete.Services;

public class RedirectService
{
    private readonly ILogger<RedirectService> _logger;
    private readonly IDatabaseService _databaseService;

    public RedirectService(ILogger<RedirectService> logger, IDatabaseService databaseService)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
    }


    public async Task<RedirectLink?> GetRedirectLinkAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL cannot be null or empty", nameof(url));

        try
        {
            // Dapper can't materialise RedirectLink? (Guid ctor param vs TEXT column) and silently
            // returned null, so every feed rebuild inserted a duplicate row. Map by hand.
            const string sql = @"SELECT Id FROM Redirects WHERE OriginalLink = @url ORDER BY rowid LIMIT 1";
            using var connection = await _databaseService.GetConnectionAsync();
            var id = await connection.QueryFirstOrDefaultAsync<string?>(sql, new { url });
            if (id is null)
            {
                _logger.LogDebug("No redirect exists yet for URL: {Url}", url);
                return null;
            }

            return new RedirectLink { OriginalLink = url, Id = id };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get redirect link for URL: {Url}", url);
            return null;
        }
    }

    public async Task<RedirectLink> GetRedirectLinkAsync(Guid id)
    {
        try
        {
            var searchId = id.ToString().ToLowerInvariant();
            const string sql = @"SELECT Id, OriginalLink FROM Redirects WHERE Id = @id";
            using var connection = await _databaseService.GetConnectionAsync();
            var result = await connection.QueryFirstOrDefaultAsync<RedirectLink>(sql, new { id = searchId });

            if (string.IsNullOrEmpty(result.Id))
            {
                // Stale/unknown links from old feeds or crawlers: expected, not a bug.
                _logger.LogInformation("Redirect not found for ID: {Id}", id);
                throw new KeyNotFoundException($"No redirect found with ID: {id}");
            }

            return result;
        }
        catch (Exception ex) when (ex is not KeyNotFoundException)
        {
            _logger.LogError(ex, "Failed to get redirect link for ID: {Id}", id);
            throw new InvalidOperationException($"Failed to retrieve redirect link for ID: {id}", ex);
        }
    }

    public async Task<RedirectLink> GetOrCreateRedirectLinkAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL cannot be null or empty", nameof(url));

        try
        {
            var existingLink = await GetRedirectLinkAsync(url);
            if (existingLink.HasValue)
            {
                return existingLink.Value;
            }

            // Single-statement insert-if-absent so concurrent feed rebuilds can't both insert; then
            // re-read so every caller gets the same (oldest) row.
            _logger.LogInformation("Creating new redirect link for {Url}", url);
            const string sql = @"INSERT INTO Redirects (OriginalLink, Id)
                                 SELECT @url, @id WHERE NOT EXISTS (SELECT 1 FROM Redirects WHERE OriginalLink = @url)";
            using (var connection = await _databaseService.GetConnectionAsync())
            {
                await connection.ExecuteAsync(sql, new { url, id = Guid.NewGuid().ToString().ToLowerInvariant() });
            }

            return await GetRedirectLinkAsync(url)
                   ?? throw new InvalidOperationException($"Failed to create redirect link for URL: {url}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get or create redirect link for URL: {Url}", url);
            throw;
        }
    }
}