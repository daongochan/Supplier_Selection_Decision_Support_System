using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class SupplierScorecardTests : IClassFixture<SupplierScorecardTests.ScorecardWebFactory>, IDisposable
{
    private readonly ApplicationDbContext _context;
    private readonly ScorecardWebFactory _factory;

    public SupplierScorecardTests(ScorecardWebFactory factory)
    {
        _factory = factory;
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("SupplierScorecardServiceDb_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    public class ScorecardWebFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "ScorecardRouteRbacDb_" + Guid.NewGuid();
        private readonly IServiceProvider _inMemoryProvider = new ServiceCollection()
            .AddEntityFrameworkInMemoryDatabase()
            .BuildServiceProvider();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");

            builder.ConfigureServices(services =>
            {
                var efDescriptors = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<ApplicationDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.GetGenericTypeDefinition().FullName != null &&
                         d.ServiceType.GetGenericTypeDefinition().FullName!.Contains("IDbContextOptionsConfiguration")))
                    .ToList();

                foreach (var d in efDescriptors)
                {
                    services.Remove(d);
                }

                services.AddDbContext<ApplicationDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_dbName)
                        .UseInternalServiceProvider(_inMemoryProvider)
                        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                });

                services.AddAuthentication("TestScorecardAuth")
                    .AddScheme<AuthenticationSchemeOptions, HeaderRoleAuthHandler>("TestScorecardAuth", _ => { });

                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = "TestScorecardAuth";
                    options.DefaultChallengeScheme = "TestScorecardAuth";
                    options.DefaultForbidScheme = "TestScorecardAuth";
                    options.DefaultScheme = "TestScorecardAuth";
                    options.DefaultSignInScheme = "TestScorecardAuth";
                });
            });
        }
    }

    public class HeaderRoleAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public HeaderRoleAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers.TryGetValue("X-Test-Role", out var vals) && !string.IsNullOrWhiteSpace(vals.FirstOrDefault())
                ? vals.First()!
                : UserRole.Expert;

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "701"),
                new Claim(ClaimTypes.Name, "testuser"),
                new Claim(ClaimTypes.Role, role),
                new Claim(ClaimTypes.GivenName, "Test Role User")
            };

            var identity = new ClaimsIdentity(claims, "TestScorecardAuth");
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, "TestScorecardAuth");

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    [Fact]
    public async Task GetScorecardAsync_ComputesWinRateTrendAndDirectionAwareCriterionBenchmarks()
    {
        var grp = new ProductGroup { GroupId = 1, GroupCode = "RAW", GroupName = "Raw Steel", Status = EntityStatus.Active };
        var sup1 = new Supplier
        {
            SupplierId = 10,
            SupplierCode = "SUP-A",
            SupplierName = "Apex Metals",
            BusinessField = "Metallurgy",
            ContactPerson = "Jane Doe",
            Email = "jane@apexmetals.example",
            Status = EntityStatus.Active,
            CreatedAt = DateTime.UtcNow.AddMonths(-6)
        };
        sup1.Groups.Add(grp);

        var sup2 = new Supplier
        {
            SupplierId = 20,
            SupplierCode = "SUP-B",
            SupplierName = "Peer Foundry",
            Status = EntityStatus.Active,
            CreatedAt = DateTime.UtcNow.AddMonths(-6)
        };
        sup2.Groups.Add(grp);

        var costCrit = new Criterion { CriteriaId = 100, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var benCrit = new Criterion { CriteriaId = 200, CriteriaCode = "C02", CriteriaName = "Quality Score", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };

        var batch1 = new EvaluationBatch
        {
            BatchId = 1,
            BatchCode = "Q1-2026",
            BatchName = "Q1 Tender",
            GroupId = 1,
            Status = BatchStatus.Completed,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddDays(-60),
            CompletedAt = DateTime.UtcNow.AddDays(-55),
            RowVersion = new byte[] { 1 }
        };
        batch1.Suppliers.Add(sup1);
        batch1.Suppliers.Add(sup2);
        batch1.Criteria.Add(costCrit);
        batch1.Criteria.Add(benCrit);

        var batch2 = new EvaluationBatch
        {
            BatchId = 2,
            BatchCode = "Q2-2026",
            BatchName = "Q2 Tender",
            GroupId = 1,
            Status = BatchStatus.Completed,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddDays(-20),
            CompletedAt = DateTime.UtcNow.AddDays(-15),
            RowVersion = new byte[] { 2 }
        };
        batch2.Suppliers.Add(sup1);
        batch2.Suppliers.Add(sup2);
        batch2.Criteria.Add(costCrit);
        batch2.Criteria.Add(benCrit);

        var batch3 = new EvaluationBatch
        {
            BatchId = 3,
            BatchCode = "Q3-2026",
            BatchName = "Q3 Draft",
            GroupId = 1,
            Status = BatchStatus.Draft,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            RowVersion = new byte[] { 3 }
        };
        batch3.Suppliers.Add(sup1);
        batch3.Suppliers.Add(sup2);

        _context.ProductGroups.Add(grp);
        _context.Suppliers.AddRange(sup1, sup2);
        _context.Criteria.AddRange(costCrit, benCrit);
        _context.EvaluationBatches.AddRange(batch1, batch2, batch3);

        // Rank & Approval records
        _context.TopsisResults.AddRange(
            new TopsisResult { BatchId = 1, SupplierId = 10, ClosenessCoefficient = 0.45m, RankNo = 2, DistanceToPis = 0.55m, DistanceToNis = 0.45m },
            new TopsisResult { BatchId = 1, SupplierId = 20, ClosenessCoefficient = 0.65m, RankNo = 1, DistanceToPis = 0.35m, DistanceToNis = 0.65m },
            new TopsisResult { BatchId = 2, SupplierId = 10, ClosenessCoefficient = 0.68m, RankNo = 1, DistanceToPis = 0.32m, DistanceToNis = 0.68m },
            new TopsisResult { BatchId = 2, SupplierId = 20, ClosenessCoefficient = 0.52m, RankNo = 2, DistanceToPis = 0.48m, DistanceToNis = 0.52m }
        );
        _context.Approvals.AddRange(
            new Approval { ApprovalId = 1, BatchId = 1, SelectedSupplierId = 20, ApprovedBy = 1, ApprovalDate = DateTime.UtcNow.AddDays(-55), Status = ApprovalStatus.Approved, IsFinal = true },
            new Approval { ApprovalId = 2, BatchId = 2, SelectedSupplierId = 10, ApprovedBy = 1, ApprovalDate = DateTime.UtcNow.AddDays(-15), Status = ApprovalStatus.Approved, IsFinal = true }
        );

        // Evaluation scores: sup1 cheaper (lower Cost = better) and higher Quality (higher Benefit = better)
        _context.EvaluationScores.AddRange(
            new EvaluationScore { BatchId = 1, SupplierId = 10, CriteriaId = 100, ScoreValue = 180m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 1, SupplierId = 20, CriteriaId = 100, ScoreValue = 220m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 1, SupplierId = 10, CriteriaId = 200, ScoreValue = 90m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 1, SupplierId = 20, CriteriaId = 200, ScoreValue = 70m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 2, SupplierId = 10, CriteriaId = 100, ScoreValue = 160m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 2, SupplierId = 20, CriteriaId = 100, ScoreValue = 200m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 2, SupplierId = 10, CriteriaId = 200, ScoreValue = 95m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = 2, SupplierId = 20, CriteriaId = 200, ScoreValue = 75m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        var service = new SupplierService(_context);
        var card = await service.GetScorecardAsync(10);

        card.Should().NotBeNull();
        card!.TotalBatchesParticipated.Should().Be(3);
        card.RankedBatchCount.Should().Be(2);
        card.ApprovedWinsCount.Should().Be(1);
        card.WinRatePercent.Should().Be(50.0);
        card.AverageRank.Should().Be(1.50m);
        card.AverageCloseness.Should().Be(0.5650m);
        card.LatestCloseness.Should().Be(0.68m);
        card.ClosenessDelta.Should().Be(0.2300m);
        card.TrendDirection.Should().Be("Up");

        card.TrendPoints.Select(t => t.BatchCode).Should().Equal("Q1-2026", "Q2-2026");
        card.BatchHistory.Select(b => b.BatchCode).Should().Equal("Q3-2026", "Q2-2026", "Q1-2026");
        card.BatchHistory[1].OutcomeLabel.Should().Be("Selected Winner");
        card.BatchHistory[2].OutcomeLabel.Should().Be("Ranked #2");

        var costBenchmark = card.CriterionBenchmarks.First(c => c.CriteriaCode == "C01");
        costBenchmark.DeltaVsPeerPercent.Should().BeGreaterThan(0);
        costBenchmark.Standing.Should().Be("Outperforming");

        var benefitBenchmark = card.CriterionBenchmarks.First(c => c.CriteriaCode == "C02");
        benefitBenchmark.DeltaVsPeerPercent.Should().BeGreaterThan(0);
        benefitBenchmark.Standing.Should().Be("Outperforming");

        (await service.GetScorecardAsync(99999)).Should().BeNull();
    }

    [Fact]
    public async Task SupplierScorecardRoute_AllowsExpertAndManagerOnDetails_WhileBlockingSupplierCrud()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (!await db.Suppliers.AnyAsync(s => s.SupplierId == 501))
            {
                db.Suppliers.Add(new Supplier
                {
                    SupplierId = 501,
                    SupplierCode = "SC-501",
                    SupplierName = "Scorecard Route Vendor",
                    Status = EntityStatus.Active,
                    CreatedAt = DateTime.UtcNow
                });
                await db.SaveChangesAsync();
            }
        }

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        // All 4 roles can read Scorecard Details
        foreach (var role in new[] { UserRole.Expert, UserRole.Manager, UserRole.PurchasingStaff, UserRole.Administrator })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/Supplier/Details/501");
            req.Headers.Add("X-Test-Role", role);
            var resp = await client.SendAsync(req);

            resp.StatusCode.Should().Be(HttpStatusCode.OK, $"{role} must be permitted to view /Supplier/Details/501");
            var body = await resp.Content.ReadAsStringAsync();
            body.Should().Contain("SUPPLIER SCORECARD").And.Contain("Scorecard Route Vendor");
        }

        // Expert & Manager remain blocked from Supplier Index & Edit CRUD
        foreach (var role in new[] { UserRole.Expert, UserRole.Manager })
        {
            using var idxReq = new HttpRequestMessage(HttpMethod.Get, "/Supplier");
            idxReq.Headers.Add("X-Test-Role", role);
            var idxResp = await client.SendAsync(idxReq);
            idxResp.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{role} must not access /Supplier CRUD list");

            using var editReq = new HttpRequestMessage(HttpMethod.Get, "/Supplier/Edit/501");
            editReq.Headers.Add("X-Test-Role", role);
            var editResp = await client.SendAsync(editReq);
            editResp.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{role} must not access /Supplier/Edit");
        }

        // PurchasingStaff retains Index CRUD access
        using var staffReq = new HttpRequestMessage(HttpMethod.Get, "/Supplier");
        staffReq.Headers.Add("X-Test-Role", UserRole.PurchasingStaff);
        var staffResp = await client.SendAsync(staffReq);
        staffResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
