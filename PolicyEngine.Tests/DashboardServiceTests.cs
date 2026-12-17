using Microsoft.EntityFrameworkCore;
using Moq;
using PolicyEngine.Persistence.Models;
using PolicyEngine.Persistence.Services;
using PolicyEngine.Persistence.Data;
using PolicyEngine.Shared.Interfaces;

namespace PolicyEngine.Tests;

public class DashboardServiceTests
{
    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a DbContext and a DashboardService that share the same tenant provider,
    /// so the global query filter and the explicit audit-log filter see the same tenant.
    /// Pass null to simulate a request where no tenant could be resolved.
    /// </summary>
    private static (AppDbContext Context, DashboardService Service) CreateSut(string? tenantId = "tenant-1")
    {
        var tenantProvider = new Mock<ITenantProvider>();
        tenantProvider.Setup(t => t.TenantId()).Returns(tenantId);
        tenantProvider.Setup(t => t.UserId()).Returns("user-1");

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var context = new AppDbContext(options, tenantProvider.Object);
        var service = new DashboardService(context, tenantProvider.Object);

        return (context, service);
    }

    private static Policy CreatePolicy(string tenantId, bool isActive, DateTime createdAt) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Policy",
        TenantId = tenantId,
        IsActive = isActive,
        CreatedAt = createdAt
    };

    private static AuditLog CreateAuditLog(string tenantId, string method, long id = 0) => new()
    {
        // If Id is 0, EF Core will treat it as a new entity and auto-generate the long
        Id = id,
        TenantId = tenantId,
        Method = method,
        Endpoint = "/api/test",
        TimestampUtc = DateTime.UtcNow,
        UserId = "user-1"
    };

    // ── Tests ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetDashboardAsync_CalculatesStatistics_Correctly()
    {
        // Arrange
        var (context, service) = CreateSut("tenant-1");
        context.Policies.AddRange(
            CreatePolicy("tenant-1", true, DateTime.UtcNow),
            CreatePolicy("tenant-1", true, DateTime.UtcNow.AddDays(-1)),
            CreatePolicy("tenant-1", false, DateTime.UtcNow.AddDays(-2))
        );
        await context.SaveChangesAsync();

        // Act
        var result = await service.GetDashboardAsync();

        // Assert
        Assert.Equal(3, result.TotalPolicies);
        Assert.Equal(2, result.ActivePolicies);
        Assert.Equal(1, result.InactivePolicies);
        Assert.Equal(67, result.ActiveRatePercent); // (2/3) * 100 rounded
    }

    [Fact]
    public async Task GetDashboardAsync_FiltersAuditLogs_ByTenant()
    {
        // Arrange
        // No policies are seeded: the tenant comes from ITenantProvider, not from policy data.
        var (context, service) = CreateSut("tenant-1");

        context.AuditLogs.AddRange(
            CreateAuditLog("tenant-1", "GET", 101),
            CreateAuditLog("tenant-2", "POST", 102)
        );
        await context.SaveChangesAsync();

        // Act
        var result = await service.GetDashboardAsync();

        // Assert
        // The tenant-2 log is a POST ("Created"), so "Viewed" proves only tenant-1's log came back.
        Assert.Single(result.RecentAuditLogs);
        Assert.Equal("Viewed", result.RecentAuditLogs.First().Action);
    }

    [Fact]
    public async Task GetDashboardAsync_ReturnsAuditLogs_WhenTenantHasNoPolicies()
    {
        // Regression test: the tenant used to be taken from the first policy,
        // so a tenant with audit logs but no policies saw no audit logs at all.

        // Arrange
        var (context, service) = CreateSut("tenant-1");
        context.AuditLogs.Add(CreateAuditLog("tenant-1", "GET", 201));
        await context.SaveChangesAsync();

        // Act
        var result = await service.GetDashboardAsync();

        // Assert
        Assert.Equal(0, result.TotalPolicies);
        Assert.Single(result.RecentAuditLogs);
    }

    [Fact]
    public async Task GetDashboardAsync_Throws_WhenTenantCannotBeResolved()
    {
        // Arrange
        var (_, service) = CreateSut(tenantId: null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetDashboardAsync());
    }

    [Fact]
    public async Task GetDashboardAsync_ReturnsRecentItems_LimitedToFive()
    {
        // Arrange
        var (context, service) = CreateSut("tenant-1");
        for (int i = 0; i < 10; i++)
        {
            context.Policies.Add(CreatePolicy("tenant-1", true, DateTime.UtcNow.AddHours(i)));
        }
        await context.SaveChangesAsync();

        // Act
        var result = await service.GetDashboardAsync();

        // Assert
        Assert.Equal(5, result.RecentPolicies.Count);
        // Verify ordering (most recent first)
        Assert.True(result.RecentPolicies[0].CreatedAt > result.RecentPolicies[1].CreatedAt);
    }

    [Fact]
    public async Task GetDashboardAsync_ReturnsEmpty_WhenNoDataExists()
    {
        // Arrange
        var (_, service) = CreateSut("tenant-1");

        // Act
        var result = await service.GetDashboardAsync();

        // Assert
        Assert.Equal(0, result.TotalPolicies);
        Assert.Empty(result.RecentPolicies);
        Assert.Empty(result.RecentAuditLogs);
    }
}
