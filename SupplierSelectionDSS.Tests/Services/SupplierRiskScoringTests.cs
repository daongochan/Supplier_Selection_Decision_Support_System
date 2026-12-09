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
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class SupplierRiskScoringTests : IClassFixture<SupplierRiskScoringTests.RiskWebFactory>
{
    private readonly RiskWebFactory _factory;

    public SupplierRiskScoringTests(RiskWebFactory factory)
    {
        _factory = factory;
    }

    public class RiskWebFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "SupplierRiskRouteDb_" + Guid.NewGuid();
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

                services.AddAuthentication("TestRiskAuth")
                    .AddScheme<AuthenticationSchemeOptions, TestRiskAuthHandler>("TestRiskAuth", _ => { });

                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = "TestRiskAuth";
                    options.DefaultChallengeScheme = "TestRiskAuth";
                    options.DefaultForbidScheme = "TestRiskAuth";
                    options.DefaultScheme = "TestRiskAuth";
                    options.DefaultSignInScheme = "TestRiskAuth";
                });
            });
        }
    }

    public class TestRiskAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public TestRiskAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "901"),
                new Claim(ClaimTypes.Name, "risktester"),
                new Claim(ClaimTypes.Role, UserRole.Expert),
                new Claim(ClaimTypes.GivenName, "Risk Tester")
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestRiskAuth"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "TestRiskAuth")));
        }
    }

    [Fact]
    public void EvaluateRisk_NewSupplierWithZeroBatches_ReturnsUnratedNew()
    {
        var svc = new SupplierRiskScoringService();
        var vm = new SupplierScorecardViewModel
        {
            SupplierId = 1,
            SupplierCode = "SUP-NEW",
            SupplierName = "New Vendor"
        };

        svc.EvaluateRisk(vm);

        vm.RiskScore.Should().Be(0);
        vm.RiskBand.Should().Be("Unrated (New)");
        vm.OlsTrendSlope.Should().BeNull();
        vm.PredictedNextCloseness.Should().BeNull();
        vm.RiskDrivers.Should().NotBeEmpty();
    }

    [Fact]
    public void EvaluateRisk_UpwardTrendAndOutperformingBenchmarks_ReturnsLowRisk()
    {
        var svc = new SupplierRiskScoringService();
        var vm = new SupplierScorecardViewModel
        {
            SupplierId = 2,
            SupplierCode = "SUP-LOW",
            ApprovedWinsCount = 3,
            RankedBatchCount = 4,
            TrendPoints = new List<SupplierScorecardTrendPoint>
            {
                new() { BatchId = 1, ClosenessCoefficient = 0.68m },
                new() { BatchId = 2, ClosenessCoefficient = 0.74m },
                new() { BatchId = 3, ClosenessCoefficient = 0.79m },
                new() { BatchId = 4, ClosenessCoefficient = 0.83m }
            },
            CriterionBenchmarks = new List<SupplierCriterionBenchmark>
            {
                new() { CriteriaCode = "C01", CriteriaName = "Quality", Standing = "Outperforming", DeltaVsPeerPercent = 12.5 }
            }
        };

        svc.EvaluateRisk(vm);

        vm.RiskBand.Should().Be("Low Risk");
        vm.RiskScore.Should().BeLessThanOrEqualTo(32);
        vm.OlsTrendSlope.Should().BeGreaterThan(0m);
        vm.PredictedNextCloseness.Should().BeGreaterThan(0.83m);
        vm.StrengthHighlights.Should().Contain(s => s.Contains("Outperforms peers"));
    }

    [Fact]
    public void EvaluateRisk_DecliningTrendAndUnderperformingBenchmarks_ReturnsHighRisk()
    {
        var svc = new SupplierRiskScoringService();
        var vm = new SupplierScorecardViewModel
        {
            SupplierId = 3,
            SupplierCode = "SUP-HIGH",
            ApprovedWinsCount = 0,
            RankedBatchCount = 4,
            TrendPoints = new List<SupplierScorecardTrendPoint>
            {
                new() { BatchId = 1, ClosenessCoefficient = 0.66m },
                new() { BatchId = 2, ClosenessCoefficient = 0.54m },
                new() { BatchId = 3, ClosenessCoefficient = 0.43m },
                new() { BatchId = 4, ClosenessCoefficient = 0.35m }
            },
            CriterionBenchmarks = new List<SupplierCriterionBenchmark>
            {
                new() { CriteriaCode = "C01", CriteriaName = "Price", Standing = "Needs Attention", DeltaVsPeerPercent = -22.0 },
                new() { CriteriaCode = "C02", CriteriaName = "Delivery", Standing = "Needs Attention", DeltaVsPeerPercent = -18.0 },
                new() { CriteriaCode = "C03", CriteriaName = "Warranty", Standing = "Needs Attention", DeltaVsPeerPercent = -10.0 },
                new() { CriteriaCode = "C04", CriteriaName = "Quality", Standing = "On Par", DeltaVsPeerPercent = 0.0 }
            }
        };

        svc.EvaluateRisk(vm);

        vm.RiskBand.Should().Be("High Risk");
        vm.RiskScore.Should().BeGreaterThan(60);
        vm.OlsTrendSlope.Should().BeLessThan(0m);
        vm.PredictedNextCloseness.Should().BeLessThan(0.35m);
        vm.RiskDrivers.Should().Contain(d => d.Contains("Downward OLS performance trend"));
    }

    [Fact]
    public async Task SupplierDetailsPage_RendersPredictiveRiskAssessmentPanel()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (!await db.Suppliers.AnyAsync(s => s.SupplierId == 55))
            {
                var grp = new ProductGroup { GroupId = 55, GroupCode = "RISK-G", GroupName = "Electronics", Status = EntityStatus.Active };
                var sup = new Supplier { SupplierId = 55, SupplierCode = "SUP-RISK", SupplierName = "Voltaic Components", Status = EntityStatus.Active, CreatedAt = DateTime.UtcNow };
                sup.Groups.Add(grp);

                var crit = new Criterion { CriteriaId = 55, CriteriaCode = "C01", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
                var batch = new EvaluationBatch
                {
                    BatchId = 55,
                    BatchCode = "B-RISK-1",
                    BatchName = "Risk Panel Integration Batch",
                    GroupId = 55,
                    Status = BatchStatus.Completed,
                    CreatedBy = 1,
                    CreatedAt = DateTime.UtcNow.AddDays(-5),
                    CompletedAt = DateTime.UtcNow.AddDays(-1),
                    RowVersion = new byte[] { 1 }
                };
                batch.Suppliers.Add(sup);
                batch.Criteria.Add(crit);

                db.ProductGroups.Add(grp);
                db.Suppliers.Add(sup);
                db.Criteria.Add(crit);
                db.EvaluationBatches.Add(batch);
                db.TopsisResults.Add(new TopsisResult
                {
                    BatchId = 55,
                    SupplierId = 55,
                    DistanceToPis = 0.05m,
                    DistanceToNis = 0.15m,
                    ClosenessCoefficient = 0.7500m,
                    RankNo = 1
                });
                await db.SaveChangesAsync();
            }
        }

        var client = _factory.CreateClient();
        var response = await client.GetAsync("/Supplier/Details/55");
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        html.Should().Contain("Predictive Risk &amp; Stability Assessment");
        html.Should().Contain("id=\"supplierRiskMeter\"");
    }
}
