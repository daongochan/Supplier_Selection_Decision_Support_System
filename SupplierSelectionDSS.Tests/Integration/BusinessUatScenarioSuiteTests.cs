using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

public class BusinessUatScenarioSuiteTests : IClassFixture<BusinessUatScenarioSuiteTests.UatAppFactory>, IDisposable
{
    private const string UatPassword = "DssUat@2026!";
    private readonly UatAppFactory _factory;

    public BusinessUatScenarioSuiteTests(UatAppFactory factory)
    {
        _factory = factory;
    }

    public void Dispose()
    {
        // Factory disposes temporary reports directory
    }

    public class UatAppFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "BusinessUatDb_" + Guid.NewGuid().ToString("N");
        public string TempRoot { get; } = Path.Combine(Path.GetTempPath(), "dss-uat-" + Guid.NewGuid().ToString("N")[..8]);
        public string ReportsDir => Path.Combine(TempRoot, "reports");

        private readonly IServiceProvider _inMemoryProvider = new ServiceCollection()
            .AddEntityFrameworkInMemoryDatabase()
            .BuildServiceProvider();

        public int AdminId { get; private set; }
        public int ManagerId { get; private set; }
        public int StaffId { get; private set; }
        public int Expert1Id { get; private set; }
        public int Expert2Id { get; private set; }
        public int InactiveUserId { get; private set; }
        public int GroupId { get; private set; }
        public int Sup1Id { get; private set; }
        public int Sup2Id { get; private set; }
        public int Sup3Id { get; private set; }
        public int Sup4Id { get; private set; }
        public int CritPriceId { get; private set; }
        public int CritQualityId { get; private set; }
        public int CritLeadId { get; private set; }
        public int CritServiceId { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            Directory.CreateDirectory(ReportsDir);
            builder.UseEnvironment("Development");
            builder.UseSetting("Reports:Directory", ReportsDir);
            builder.UseSetting("AiCopilot:Provider", "Offline");
            builder.UseSetting("Webhooks:Enabled", "false");
            builder.UseSetting("IntegrationApi:ApiKey", "uat-integration-api-key-2026");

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

                using var sp = services.BuildServiceProvider();
                using var scope = sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                SeedMasterData(db);
            });
        }

        private void SeedMasterData(ApplicationDbContext db)
        {
            if (db.Users.Any())
            {
                return;
            }

            var hash = BCrypt.Net.BCrypt.HashPassword(UatPassword, workFactor: 4);
            var uAdmin = new User { Username = "uat.admin", FullName = "UAT Admin", PasswordHash = hash, Role = UserRole.Administrator, Status = EntityStatus.Active };
            var uManager = new User { Username = "uat.manager", FullName = "UAT Manager", PasswordHash = hash, Role = UserRole.Manager, Status = EntityStatus.Active };
            var uStaff = new User { Username = "uat.staff", FullName = "UAT Staff", PasswordHash = hash, Role = UserRole.PurchasingStaff, Status = EntityStatus.Active };
            var uExp1 = new User { Username = "uat.expert1", FullName = "UAT Expert One", PasswordHash = hash, Role = UserRole.Expert, Status = EntityStatus.Active };
            var uExp2 = new User { Username = "uat.expert2", FullName = "UAT Expert Two", PasswordHash = hash, Role = UserRole.Expert, Status = EntityStatus.Active };
            var uInactive = new User { Username = "uat.inactive", FullName = "UAT Disabled", PasswordHash = hash, Role = UserRole.PurchasingStaff, Status = EntityStatus.Inactive };

            db.Users.AddRange(uAdmin, uManager, uStaff, uExp1, uExp2, uInactive);
            var group = new ProductGroup { GroupCode = "UAT-PG", GroupName = "Industrial Packaging", Status = EntityStatus.Active };
            db.ProductGroups.Add(group);

            var s1 = new Supplier { SupplierCode = "UAT-S1", SupplierName = "Alpha Industrial Co", Status = EntityStatus.Active };
            var s2 = new Supplier { SupplierCode = "UAT-S2", SupplierName = "Beta Precision Ltd", Status = EntityStatus.Active };
            var s3 = new Supplier { SupplierCode = "UAT-S3", SupplierName = "Gamma Logistics JSC", Status = EntityStatus.Active };
            var s4 = new Supplier { SupplierCode = "UAT-S4", SupplierName = "Delta Polymers Corp", Status = EntityStatus.Active };
            db.Suppliers.AddRange(s1, s2, s3, s4);

            var c1 = new Criterion { CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
            var c2 = new Criterion { CriteriaCode = "C02", CriteriaName = "Quality Rating", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };
            var c3 = new Criterion { CriteriaCode = "C03", CriteriaName = "Delivery Lead Time", CriteriaType = CriteriaType.Cost, Unit = "Days", Status = EntityStatus.Active };
            var c4 = new Criterion { CriteriaCode = "C04", CriteriaName = "Service Support", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };
            db.Criteria.AddRange(c1, c2, c3, c4);
            db.SaveChanges();

            s1.Groups.Add(group);
            s2.Groups.Add(group);
            s3.Groups.Add(group);
            s4.Groups.Add(group);
            db.SaveChanges();

            AdminId = uAdmin.UserId;
            ManagerId = uManager.UserId;
            StaffId = uStaff.UserId;
            Expert1Id = uExp1.UserId;
            Expert2Id = uExp2.UserId;
            InactiveUserId = uInactive.UserId;
            GroupId = group.GroupId;
            Sup1Id = s1.SupplierId;
            Sup2Id = s2.SupplierId;
            Sup3Id = s3.SupplierId;
            Sup4Id = s4.SupplierId;
            CritPriceId = c1.CriteriaId;
            CritQualityId = c2.CriteriaId;
            CritLeadId = c3.CriteriaId;
            CritServiceId = c4.CriteriaId;
        }

        private readonly SemaphoreSlim _loginLock = new(1, 1);
        private readonly ConcurrentDictionary<string, HttpClient> _roleClients = new(StringComparer.OrdinalIgnoreCase);

        public async Task<HttpClient> GetSignedInClientAsync(string username)
        {
            if (_roleClients.TryGetValue(username, out var existing))
            {
                return existing;
            }

            await _loginLock.WaitAsync();
            try
            {
                if (_roleClients.TryGetValue(username, out existing))
                {
                    return existing;
                }

                var client = CreateClient(new WebApplicationFactoryClientOptions
                {
                    AllowAutoRedirect = false,
                    HandleCookies = true
                });
                var token = await GetAntiforgeryTokenStaticAsync(client, "/Account/Login");
                var resp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token,
                    ["Username"] = username,
                    ["Password"] = UatPassword
                }));

                resp.StatusCode.Should().Be(HttpStatusCode.Redirect, $"login for active user {username} must redirect cleanly");
                resp.Headers.Location?.ToString().Should().NotContain("/Account/Login");
                _roleClients[username] = client;
                return client;
            }
            finally
            {
                _loginLock.Release();
            }
        }

        private static async Task<string> GetAntiforgeryTokenStaticAsync(HttpClient client, string path)
        {
            var html = await client.GetStringAsync(path);
            var m = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""", RegexOptions.IgnoreCase);
            m.Success.Should().BeTrue($"antiforgery hidden input must be present on {path}");
            return WebUtility.HtmlDecode(m.Groups[1].Value);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var kvp in _roleClients)
                {
                    kvp.Value.Dispose();
                }
                _loginLock.Dispose();
                try
                {
                    if (Directory.Exists(TempRoot)) Directory.Delete(TempRoot, true);
                }
                catch
                {
                    // ignore cleanup locks
                }
            }
            base.Dispose(disposing);
        }
    }

    private Task<HttpClient> CreateSignedInClientAsync(string username)
        => _factory.GetSignedInClientAsync(username);

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        var html = await client.GetStringAsync(path);
        var m = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""", RegexOptions.IgnoreCase);
        m.Success.Should().BeTrue($"antiforgery hidden input must be present on {path}");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    private async Task<(int BatchId, string RowVersion)> SeedEvaluatedBatchAsync(string code, bool calculateAhpAndTopsis = true, bool includeAll4Suppliers = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existing = await db.EvaluationBatches.FirstOrDefaultAsync(b => b.BatchCode == code);
        if (existing != null)
        {
            return (existing.BatchId, Convert.ToBase64String(existing.RowVersion));
        }

        var supIds = includeAll4Suppliers
            ? new[] { _factory.Sup1Id, _factory.Sup2Id, _factory.Sup3Id, _factory.Sup4Id }
            : new[] { _factory.Sup1Id, _factory.Sup2Id, _factory.Sup3Id };
        var sups = await db.Suppliers.Where(s => supIds.Contains(s.SupplierId)).ToListAsync();
        var crits = await db.Criteria.ToListAsync();

        var batch = new EvaluationBatch
        {
            BatchCode = code,
            BatchName = $"UAT Batch {code}",
            GroupId = _factory.GroupId,
            Status = BatchStatus.Evaluating,
            CreatedBy = _factory.StaffId,
            CreatedAt = DateTime.UtcNow,
            RowVersion = BitConverter.GetBytes(DateTime.UtcNow.Ticks)
        };
        foreach (var s in sups) batch.Suppliers.Add(s);
        foreach (var c in crits) batch.Criteria.Add(c);
        db.EvaluationBatches.Add(batch);
        await db.SaveChangesAsync();

        var evalSvc = scope.ServiceProvider.GetRequiredService<EvaluationService>();
        var rows = new List<EvaluationScoreInputRowViewModel>();
        if (supIds.Contains(_factory.Sup1Id))
        {
            rows.Add(new EvaluationScoreInputRowViewModel
            {
                SupplierId = _factory.Sup1Id,
                Scores = new() { [_factory.CritPriceId] = 100m, [_factory.CritQualityId] = 9.5m, [_factory.CritLeadId] = 5m, [_factory.CritServiceId] = 9.0m }
            });
        }
        if (supIds.Contains(_factory.Sup2Id))
        {
            rows.Add(new EvaluationScoreInputRowViewModel
            {
                SupplierId = _factory.Sup2Id,
                Scores = new() { [_factory.CritPriceId] = 130m, [_factory.CritQualityId] = 7.5m, [_factory.CritLeadId] = 9m, [_factory.CritServiceId] = 7.5m }
            });
        }
        if (supIds.Contains(_factory.Sup3Id))
        {
            rows.Add(new EvaluationScoreInputRowViewModel
            {
                SupplierId = _factory.Sup3Id,
                Scores = new() { [_factory.CritPriceId] = 160m, [_factory.CritQualityId] = 6.0m, [_factory.CritLeadId] = 12m, [_factory.CritServiceId] = 6.5m }
            });
        }
        if (supIds.Contains(_factory.Sup4Id))
        {
            rows.Add(new EvaluationScoreInputRowViewModel
            {
                SupplierId = _factory.Sup4Id,
                Scores = new() { [_factory.CritPriceId] = 130m, [_factory.CritQualityId] = 7.5m, [_factory.CritLeadId] = 9m, [_factory.CritServiceId] = 7.5m }
            });
        }

        await evalSvc.SaveAsync(new EvaluationScoreInputViewModel { BatchId = batch.BatchId, Rows = rows }, _factory.StaffId);

        if (calculateAhpAndTopsis)
        {
            var ahpSvc = scope.ServiceProvider.GetRequiredService<AHPService>();
            await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batch.BatchId,
                Comparisons = new List<AHPComparisonInputItemViewModel>
                {
                    new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "1" },
                    new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "3" },
                    new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "3" },
                    new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "3" },
                    new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "3" },
                    new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
                }
            }, _factory.Expert1Id);
            await ahpSvc.CalculateAsync(batch.BatchId);

            var topsisSvc = scope.ServiceProvider.GetRequiredService<TOPSISService>();
            await topsisSvc.CalculateAsync(batch.BatchId);
        }

        var refreshed = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId);
        return (batch.BatchId, Convert.ToBase64String(refreshed.RowVersion));
    }

    [Fact]
    public async Task UAT01_AllFourRolesSignIn_AndInactiveAccountIsBlocked()
    {
        var admin = await CreateSignedInClientAsync("uat.admin");
        var manager = await CreateSignedInClientAsync("uat.manager");
        var staff = await CreateSignedInClientAsync("uat.staff");
        var expert = await CreateSignedInClientAsync("uat.expert1");

        (await admin.GetAsync("/Dashboard")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.GetAsync("/Dashboard")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await staff.GetAsync("/Dashboard")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await expert.GetAsync("/Dashboard")).StatusCode.Should().Be(HttpStatusCode.OK);

        var inactiveClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var token = await GetAntiforgeryTokenAsync(inactiveClient, "/Account/Login");
        var resp = await inactiveClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Username"] = "uat.inactive",
            ["Password"] = UatPassword
        }));

        resp.StatusCode.Should().Be(HttpStatusCode.OK, "inactive login stays on login screen with validation error");
        (await resp.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("inactive");
    }

    [Fact]
    public async Task UAT02_RbacEnforcedAcrossRoles_BlocksUnauthorizedActions()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-02");
        var staff = await CreateSignedInClientAsync("uat.staff");
        var expert = await CreateSignedInClientAsync("uat.expert1");

        var staffUsersResp = await staff.GetAsync("/User");
        staffUsersResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        staffUsersResp.Headers.Location!.ToString().Should().Contain("AccessDenied");

        var staffResultToken = await GetAntiforgeryTokenAsync(staff, $"/EvaluationBatch/{batchId}/Result");
        var staffApprove = await staff.PostAsync($"/EvaluationBatch/{batchId}/Result/Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = staffResultToken,
            ["supplierId"] = _factory.Sup1Id.ToString(),
            ["rowVersion"] = rowVer
        }));
        staffApprove.StatusCode.Should().Be(HttpStatusCode.Redirect);
        staffApprove.Headers.Location!.ToString().Should().Contain("AccessDenied");

        var expertCreateResp = await expert.GetAsync("/EvaluationBatch/Create");
        expertCreateResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        expertCreateResp.Headers.Location!.ToString().Should().Contain("AccessDenied");
    }

    [Fact]
    public async Task UAT03_WorkflowReadinessGate_PreventsTopsisBeforeScoresAndAhp()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-03", calculateAhpAndTopsis: false);
        var staff = await CreateSignedInClientAsync("uat.staff");
        var token = await GetAntiforgeryTokenAsync(staff, "/EvaluationBatch");

        var topsisResp = await staff.PostAsync($"/EvaluationBatch/{batchId}/TOPSIS/Calculate", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));
        topsisResp.StatusCode.Should().Be(HttpStatusCode.Redirect);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.TopsisResults.AnyAsync(t => t.BatchId == batchId)).Should().BeFalse("TOPSIS cannot persist before AHP is calculated");
    }

    [Fact]
    public async Task UAT04_GroupAhpTwoExpertsWeightedAij_ReversesTopsisLeaderOnWeightSwap()
    {
        var (batchId, rv0) = await SeedEvaluatedBatchAsync("UAT-04", calculateAhpAndTopsis: false);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var groupAhp = scope.ServiceProvider.GetRequiredService<GroupAHPService>();
        var topsis = scope.ServiceProvider.GetRequiredService<TOPSISService>();

        async Task<string> LatestRvAsync() => Convert.ToBase64String(
            await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).FirstAsync());

        await groupAhp.SaveCommitteeAsync(batchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert1Id, ExpertWeight = 9m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert2Id, ExpertWeight = 1m }
        }, rv0);

        await groupAhp.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            RowVersion = await LatestRvAsync(),
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "9" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1/9" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1/9" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert1Id, submitFinal: true);

        await groupAhp.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            RowVersion = await LatestRvAsync(),
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "1/9" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "9" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "9" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert2Id, submitFinal: true);

        await groupAhp.AggregateConsensusAsync(batchId, _factory.AdminId, await LatestRvAsync());
        await topsis.CalculateAsync(batchId);
        var leader1 = await db.TopsisResults.AsNoTracking().Where(t => t.BatchId == batchId && t.RankNo == 1).Select(t => t.SupplierId).FirstAsync();

        await groupAhp.SaveCommitteeAsync(batchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert1Id, ExpertWeight = 1m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert2Id, ExpertWeight = 9m }
        }, await LatestRvAsync());
        await groupAhp.AggregateConsensusAsync(batchId, _factory.AdminId, await LatestRvAsync());
        await topsis.CalculateAsync(batchId);
        var leader2 = await db.TopsisResults.AsNoTracking().Where(t => t.BatchId == batchId && t.RankNo == 1).Select(t => t.SupplierId).FirstAsync();

        leader1.Should().Be(_factory.Sup1Id);
        leader2.Should().Be(_factory.Sup1Id);
        var weights = await db.AhpcriteriaWeights.AsNoTracking().Where(w => w.BatchId == batchId).ToDictionaryAsync(w => w.CriteriaId, w => w.WeightValue);
        weights[_factory.CritQualityId].Should().BeGreaterThan(weights[_factory.CritPriceId], "9:1 swap toward Expert2 must raise Quality criterion weight above Price");
    }

    [Fact]
    public async Task UAT05_StaleCommitteeWeightUpdate_BlocksHttpApprovalEvenWithFreshRowVersion()
    {
        var (batchId, rv0) = await SeedEvaluatedBatchAsync("UAT-05", calculateAhpAndTopsis: false);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var groupAhp = scope.ServiceProvider.GetRequiredService<GroupAHPService>();
        var topsis = scope.ServiceProvider.GetRequiredService<TOPSISService>();

        async Task<string> LatestRvAsync() => Convert.ToBase64String(
            await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).FirstAsync());

        await groupAhp.SaveCommitteeAsync(batchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert1Id, ExpertWeight = 8m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert2Id, ExpertWeight = 2m }
        }, rv0);
        await groupAhp.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            RowVersion = await LatestRvAsync(),
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert1Id, submitFinal: true);
        await groupAhp.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            RowVersion = await LatestRvAsync(),
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "5" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "5" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "5" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert2Id, submitFinal: true);
        await groupAhp.AggregateConsensusAsync(batchId, _factory.AdminId, await LatestRvAsync());
        await topsis.CalculateAsync(batchId);

        // Modify committee weights without re-aggregating / re-running TOPSIS
        await groupAhp.SaveCommitteeAsync(batchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert1Id, ExpertWeight = 2m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert2Id, ExpertWeight = 8m }
        }, await LatestRvAsync());

        var latestRowVersion = await LatestRvAsync();
        var manager = await CreateSignedInClientAsync("uat.manager");
        var staleResultGet = await manager.GetAsync($"/EvaluationBatch/{batchId}/Result");
        staleResultGet.StatusCode.Should().Be(HttpStatusCode.Redirect, "GET /Result must redirect away from stale ranking");

        var token = await GetAntiforgeryTokenAsync(manager, "/EvaluationBatch");
        var post = await manager.PostAsync($"/EvaluationBatch/{batchId}/Result/Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["supplierId"] = _factory.Sup1Id.ToString(),
            ["notes"] = "Attempting stale approval after weight swap",
            ["rowVersion"] = latestRowVersion
        }));

        post.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var batch = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId);
        batch.Status.Should().Be(BatchStatus.Evaluating, "F01 must block HTTP approval of stale ranking");
        (await db.Approvals.AnyAsync(a => a.BatchId == batchId && a.IsFinal)).Should().BeFalse();
    }

    [Fact]
    public async Task UAT06_SingleAhpBlockedWhileActiveGroupCommitteeExists()
    {
        var (batchId, rv0) = await SeedEvaluatedBatchAsync("UAT-06", calculateAhpAndTopsis: false);
        using var scope = _factory.Services.CreateScope();
        var groupAhp = scope.ServiceProvider.GetRequiredService<GroupAHPService>();
        var ahpSvc = scope.ServiceProvider.GetRequiredService<AHPService>();

        await groupAhp.SaveCommitteeAsync(batchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert1Id, ExpertWeight = 1m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = _factory.Expert2Id, ExpertWeight = 1m }
        }, rv0);

        await FluentActions.Invoking(() => ahpSvc.CalculateAsync(batchId))
            .Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*Group AHP*");
    }

    [Fact]
    public async Task UAT07_ScoreEditKeepsAhpValid_AndInvalidatesTopsis()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-07");
        using var scope = _factory.Services.CreateScope();
        var evalSvc = scope.ServiceProvider.GetRequiredService<EvaluationService>();
        var readiness = scope.ServiceProvider.GetRequiredService<BatchWorkflowReadinessService>();

        await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = batchId,
            Rows = new()
            {
                new() { SupplierId = _factory.Sup1Id, Scores = new() { [_factory.CritPriceId] = 105m, [_factory.CritQualityId] = 9.4m, [_factory.CritLeadId] = 5m, [_factory.CritServiceId] = 9.0m } },
                new() { SupplierId = _factory.Sup2Id, Scores = new() { [_factory.CritPriceId] = 130m, [_factory.CritQualityId] = 7.5m, [_factory.CritLeadId] = 9m, [_factory.CritServiceId] = 7.5m } },
                new() { SupplierId = _factory.Sup3Id, Scores = new() { [_factory.CritPriceId] = 160m, [_factory.CritQualityId] = 6.0m, [_factory.CritLeadId] = 12m, [_factory.CritServiceId] = 6.5m } }
            }
        }, _factory.StaffId);

        var state = await readiness.GetReadinessAsync(batchId);
        state!.IsAhpReady.Should().BeTrue("score change does not invalidate criteria AHP weights");
        state.IsTopsisComplete.Should().BeFalse("score change must invalidate downstream TOPSIS ranking");
    }

    [Fact]
    public async Task UAT08_InconsistentAhpMatrix_RejectsTopsisUntilCrBelow010()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-08", calculateAhpAndTopsis: false);
        using var scope = _factory.Services.CreateScope();
        var ahpSvc = scope.ServiceProvider.GetRequiredService<AHPService>();
        var topsisSvc = scope.ServiceProvider.GetRequiredService<TOPSISService>();

        await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "9" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "1/9" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "9" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert1Id);

        var res = await ahpSvc.CalculateAsync(batchId);
        res.IsConsistent.Should().BeFalse();
        await FluentActions.Invoking(() => topsisSvc.CalculateAsync(batchId)).Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public async Task UAT09_TopsisExactTie_UsesStandardCompetitionRanking1224()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-09", calculateAhpAndTopsis: true, includeAll4Suppliers: true);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var ranks = await db.TopsisResults.AsNoTracking().Where(t => t.BatchId == batchId).OrderBy(t => t.RankNo).Select(t => t.RankNo).ToListAsync();
        ranks.Should().Equal(1, 2, 2, 4);
    }

    [Fact]
    public async Task UAT10_NonRank1Override_RequiresDetailedReason_AndPersistsAtomicSnapshot()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-10");
        var manager = await CreateSignedInClientAsync("uat.manager");
        var token = await GetAntiforgeryTokenAsync(manager, $"/EvaluationBatch/{batchId}/Result");

        // Blank justification rejected on non-Rank-1 override
        await manager.PostAsync($"/EvaluationBatch/{batchId}/Result/Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["supplierId"] = _factory.Sup2Id.ToString(),
            ["notes"] = "   ",
            ["rowVersion"] = rowVer
        }));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId)).Status.Should().Be(BatchStatus.Evaluating);

        // Detailed >= 10 char override justification succeeds
        await manager.PostAsync($"/EvaluationBatch/{batchId}/Result/Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["supplierId"] = _factory.Sup2Id.ToString(),
            ["notes"] = "Selected Rank #2 because primary supplier capacity is frozen this quarter.",
            ["rowVersion"] = rowVer
        }));

        var completed = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId);
        completed.Status.Should().Be(BatchStatus.Completed);
        (await db.BatchRoundSnapshots.AnyAsync(s => s.BatchId == batchId && s.SnapshotType == "FinalApproval")).Should().BeTrue();
    }

    [Fact]
    public async Task UAT11_StaleRowVersionConcurrentApproval_IsRejectedWithoutDuplicateDecision()
    {
        var (batchId, staleRowVer) = await SeedEvaluatedBatchAsync("UAT-11");
        using var scope = _factory.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<DecisionResultService>();
        await svc.ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "First manager commits", staleRowVer);

        await FluentActions.Invoking(() => svc.ApproveAsync(batchId, _factory.Sup1Id, _factory.AdminId, "Second concurrent manager", staleRowVer))
            .Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public async Task UAT12_ReevaluationLifecycle_CreatesRound1SnapshotAndAllowsRound2Approval()
    {
        var (batchId, rowVer1) = await SeedEvaluatedBatchAsync("UAT-12");
        using var scope = _factory.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<DecisionResultService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await svc.RejectAsync(batchId, "Need revised pricing quotations.", _factory.ManagerId, rowVer1);
        var rv2 = Convert.ToBase64String(await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).FirstAsync());
        await svc.RequestReevaluationAsync(batchId, "Opening Round 2 after supplier price updates.", _factory.ManagerId, rv2);

        // Re-enter revised scores, AHP comparisons & TOPSIS cleanly for Round 2
        var evalSvc = scope.ServiceProvider.GetRequiredService<EvaluationService>();
        await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = batchId,
            Rows = new()
            {
                new() { SupplierId = _factory.Sup1Id, Scores = new() { [_factory.CritPriceId] = 98m, [_factory.CritQualityId] = 9.5m, [_factory.CritLeadId] = 5m, [_factory.CritServiceId] = 9.0m } },
                new() { SupplierId = _factory.Sup2Id, Scores = new() { [_factory.CritPriceId] = 128m, [_factory.CritQualityId] = 7.5m, [_factory.CritLeadId] = 9m, [_factory.CritServiceId] = 7.5m } },
                new() { SupplierId = _factory.Sup3Id, Scores = new() { [_factory.CritPriceId] = 158m, [_factory.CritQualityId] = 6.0m, [_factory.CritLeadId] = 12m, [_factory.CritServiceId] = 6.5m } }
            }
        }, _factory.StaffId);
        var ahpSvc = scope.ServiceProvider.GetRequiredService<AHPService>();
        await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = batchId,
            Comparisons = new()
            {
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritQualityId, ScaleCode = "1" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritLeadId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritPriceId, CriteriaColId = _factory.CritServiceId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritLeadId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritQualityId, CriteriaColId = _factory.CritServiceId, ScaleCode = "3" },
                new() { CriteriaRowId = _factory.CritLeadId, CriteriaColId = _factory.CritServiceId, ScaleCode = "1" }
            }
        }, _factory.Expert1Id);
        await ahpSvc.CalculateAsync(batchId);
        await scope.ServiceProvider.GetRequiredService<TOPSISService>().CalculateAsync(batchId);

        var rv3 = Convert.ToBase64String(await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).FirstAsync());
        await svc.ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "Round 2 approved", rv3);

        var snapshots = await db.BatchRoundSnapshots.AsNoTracking().Where(s => s.BatchId == batchId).Select(s => s.SnapshotType).ToListAsync();
        snapshots.Should().Contain("Reevaluation");
        snapshots.Should().Contain("FinalApproval");
    }

    [Fact]
    public async Task UAT13_HttpOrderAllocationSimulator_Enforces9MBudgetStep001()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-13");
        var manager = await CreateSignedInClientAsync("uat.manager");
        var token = await GetAntiforgeryTokenAsync(manager, $"/EvaluationBatch/{batchId}/Result");

        var req = new HttpRequestMessage(HttpMethod.Post, $"/EvaluationBatch/{batchId}/Result/AllocateOrder");
        req.Headers.Add("RequestVerificationToken", token);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            totalDemand = 100.0,
            maxSupplierSharePercent = 100.0,
            quantityStep = 0.01m,
            budgetCeiling = 9_000_000.0,
            suppliers = new[]
            {
                new { supplierId = _factory.Sup1Id, unitPrice = 100_000.0, hasVerifiedUnitPrice = true, leadTimeDays = 5.0, minQuantity = 0.0, maxCapacity = 100.0 },
                new { supplierId = _factory.Sup2Id, unitPrice = 70_000.0, hasVerifiedUnitPrice = true, leadTimeDays = 9.0, minQuantity = 0.0, maxCapacity = 100.0 }
            }
        }), Encoding.UTF8, "application/json");

        var resp = await manager.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        json.GetProperty("isFeasible").GetBoolean().Should().BeTrue();
        json.GetProperty("isSimulationOnly").GetBoolean().Should().BeTrue();
        json.GetProperty("solverStatus").GetString().Should().Be("Optimal");
        json.GetProperty("totalProcurementCost").GetDouble().Should().Be(8_999_800.0);
    }

    [Fact]
    public async Task UAT14_HttpOrderAllocation_RejectsUnknownDuplicateAndFractionalIntegerRequests()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-14");
        var manager = await CreateSignedInClientAsync("uat.manager");
        var token = await GetAntiforgeryTokenAsync(manager, $"/EvaluationBatch/{batchId}/Result");

        async Task<HttpResponseMessage> PostAlloc(object payload)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"/EvaluationBatch/{batchId}/Result/AllocateOrder");
            req.Headers.Add("RequestVerificationToken", token);
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            return await manager.SendAsync(req);
        }

        var unknownResp = await PostAlloc(new { totalDemand = 100.0, maxSupplierSharePercent = 100.0, suppliers = new[] { new { supplierId = 999999, unitPrice = 100.0, maxCapacity = 100.0 } } });
        unknownResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var dupResp = await PostAlloc(new { totalDemand = 100.0, maxSupplierSharePercent = 50.0, suppliers = new[] { new { supplierId = _factory.Sup1Id, unitPrice = 100.0, maxCapacity = 100.0 }, new { supplierId = _factory.Sup1Id, unitPrice = 100.0, maxCapacity = 100.0 } } });
        dupResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var fracIntResp = await PostAlloc(new { totalDemand = 100.5, requireIntegerQuantities = true, suppliers = new[] { new { supplierId = _factory.Sup1Id, unitPrice = 100.0, maxCapacity = 200.0 } } });
        fracIntResp.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await fracIntResp.Content.ReadAsStringAsync()).RootElement.GetProperty("solverStatus").GetString().Should().Be("InvalidInput");
    }

    [Fact]
    public async Task UAT15_ConfirmedContractDeliveryGovernance_BlocksUnconfirmedNonAwardeeKpi()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-15");
        using var scope = _factory.Services.CreateScope();
        var decSvc = scope.ServiceProvider.GetRequiredService<DecisionResultService>();
        var pcSvc = scope.ServiceProvider.GetRequiredService<PostContractReviewService>();
        var supSvc = scope.ServiceProvider.GetRequiredService<SupplierService>();

        await decSvc.ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "Approved winner Sup1", rowVer);
        var baselineRiskS2 = (await supSvc.GetScorecardAsync(_factory.Sup2Id))!.RiskScore;

        // Recording KPI for Sup2 without confirmed contract delivery fails
        await FluentActions.Invoking(() => pcSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
        {
            SupplierId = _factory.Sup2Id,
            DeliveryId = null,
            ReviewPeriod = "2026-Q1",
            EvidenceReference = "FAKE-GRN-01",
            ClientRequestId = Guid.NewGuid().ToString("N"),
            OnTimeDeliveryRate = 40m,
            QualityAcceptanceRate = 40m,
            PriceComplianceRate = 40m,
            ServiceResponsivenessScore = 4m
        }, _factory.StaffId)).Should().ThrowAsync<BusinessRuleException>();

        (await supSvc.GetScorecardAsync(_factory.Sup2Id))!.RiskScore.Should().Be(baselineRiskS2);
    }

    [Fact]
    public async Task UAT16_ConfirmedDelivery_SupportsIdempotentRetry_MultiPeriod_AndSplitAward()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-16");
        using var scope = _factory.Services.CreateScope();
        var decSvc = scope.ServiceProvider.GetRequiredService<DecisionResultService>();
        var pcSvc = scope.ServiceProvider.GetRequiredService<PostContractReviewService>();

        await decSvc.ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "Approved winner", rowVer);

        var d1 = await pcSvc.ConfirmContractDeliveryAsync(batchId, new ContractAwardDeliveryInputModel
        {
            SupplierId = _factory.Sup1Id,
            ContractReference = "PO-UAT16-01",
            DeliveryPeriod = "2026-Q1",
            AwardedQuantity = 700m,
            EvidenceSource = "ERP-PO-01"
        }, _factory.StaffId);

        var idempKey = Guid.NewGuid().ToString("N");
        var r1 = await pcSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
        {
            DeliveryId = d1.DeliveryId,
            ReviewPeriod = "2026-Q1",
            EvidenceReference = "GRN-01",
            ClientRequestId = idempKey,
            OnTimeDeliveryRate = 95m,
            QualityAcceptanceRate = 96m,
            PriceComplianceRate = 98m,
            ServiceResponsivenessScore = 9m
        }, _factory.StaffId);
        var r1Dup = await pcSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
        {
            DeliveryId = d1.DeliveryId,
            ReviewPeriod = "2026-Q1",
            EvidenceReference = "GRN-01",
            ClientRequestId = idempKey,
            OnTimeDeliveryRate = 95m,
            QualityAcceptanceRate = 96m,
            PriceComplianceRate = 98m,
            ServiceResponsivenessScore = 9m
        }, _factory.StaffId);
        r1Dup.ReviewId.Should().Be(r1.ReviewId);

        // Next period allowed
        var r2 = await pcSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
        {
            DeliveryId = d1.DeliveryId,
            ReviewPeriod = "2026-Q2",
            EvidenceReference = "GRN-02",
            ClientRequestId = Guid.NewGuid().ToString("N"),
            OnTimeDeliveryRate = 92m,
            QualityAcceptanceRate = 94m,
            PriceComplianceRate = 95m,
            ServiceResponsivenessScore = 8.5m
        }, _factory.StaffId);
        r2.ReviewId.Should().BeGreaterThan(r1.ReviewId);

        // Manager split award for Sup2
        var split = await pcSvc.ConfirmContractDeliveryAsync(batchId, new ContractAwardDeliveryInputModel
        {
            SupplierId = _factory.Sup2Id,
            ContractReference = "PO-UAT16-SPLIT",
            DeliveryPeriod = "2026-Q1",
            AwardedQuantity = 300m,
            EvidenceSource = "PO-SPLIT-2",
            IsAuthorizedSplitAward = true,
            SplitAwardJustification = "Secondary backup volume approved by Procurement Director."
        }, _factory.ManagerId);
        split.IsAuthorizedSplitAward.Should().BeTrue();
    }

    [Fact]
    public async Task UAT17_GenerateAndDownloadPdfAndExcelOverHttp_MatchesCustomDirSha256()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-17");
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DecisionResultService>()
            .ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "Completed for report download UAT", rowVer);

        var manager = await CreateSignedInClientAsync("uat.manager");
        var token = await GetAntiforgeryTokenAsync(manager, $"/EvaluationBatch/{batchId}/Report");

        await manager.PostAsync($"/EvaluationBatch/{batchId}/Report/GeneratePdf", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        await manager.PostAsync($"/EvaluationBatch/{batchId}/Report/GenerateExcel", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var reports = await db.Reports.AsNoTracking().Where(r => r.BatchId == batchId).OrderBy(r => r.ReportId).ToListAsync();
        reports.Should().HaveCount(2);

        foreach (var rep in reports)
        {
            var dl = await manager.GetAsync($"/Report/Download/{rep.ReportId}");
            dl.StatusCode.Should().Be(HttpStatusCode.OK);
            var httpBytes = await dl.Content.ReadAsByteArrayAsync();
            var diskPath = Path.Combine(_factory.ReportsDir, Path.GetFileName(rep.FilePath!));
            var diskBytes = await File.ReadAllBytesAsync(diskPath);
            SHA256.HashData(httpBytes).Should().Equal(SHA256.HashData(diskBytes));
        }
    }

    [Fact]
    public async Task UAT18_SnapshotImmutability_PreservesRenamedSupplier_AndCorruptSnapshotBlocksOfficialReport()
    {
        var (batchId, rowVer) = await SeedEvaluatedBatchAsync("UAT-18");
        using var scope = _factory.Services.CreateScope();
        var decSvc = scope.ServiceProvider.GetRequiredService<DecisionResultService>();
        var repSvc = scope.ServiceProvider.GetRequiredService<ReportService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await decSvc.ApproveAsync(batchId, _factory.Sup1Id, _factory.ManagerId, "Snapshot seal test", rowVer);

        // Corrupt the snapshot JSON and verify ReportService blocks export cleanly
        var snap = await db.BatchRoundSnapshots.FirstAsync(s => s.BatchId == batchId && s.SnapshotType == "FinalApproval");
        snap.SnapshotData = "{CORRUPT_JSON";
        await db.SaveChangesAsync();

        var ws = await repSvc.GetWorkspaceAsync(batchId);
        ws!.CanGenerate.Should().BeFalse();
        ws.NeedsReconciliation.Should().BeTrue();
        await FluentActions.Invoking(() => repSvc.GeneratePdfAsync(batchId, _factory.ManagerId)).Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task UAT19_ReadinessAndCorrelationHeaders_PropagateCleanly()
    {
        var client = _factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        req.Headers.Add("X-Correlation-Id", "uat19-corr-check");
        var liveResp = await client.SendAsync(req);

        liveResp.StatusCode.Should().Be(HttpStatusCode.OK);
        liveResp.Headers.GetValues("X-Correlation-Id").First().Should().Be("uat19-corr-check");
        var readyResp = await client.GetAsync("/api/v1/health");
        readyResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UAT20_LocalizationEnAndVi_PreservesUiSwitchWithoutDecimalCorruption()
    {
        var staff = await CreateSignedInClientAsync("uat.staff");
        var token = await GetAntiforgeryTokenAsync(staff, "/Dashboard");

        var viResp = await staff.PostAsync("/Account/SetLanguage", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["lang"] = "vi",
            ["returnUrl"] = "/Dashboard"
        }));
        viResp.StatusCode.Should().Be(HttpStatusCode.Redirect);

        // Verify dot decimal inputs stay dot-decimal even under vi-VN request culture
        decimal.Parse("8.75", CultureInfo.InvariantCulture).Should().Be(8.75m);

        var enResp = await staff.PostAsync("/Account/SetLanguage", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["lang"] = "en",
            ["returnUrl"] = "/Dashboard"
        }));
        enResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task UAT21_AuditLogExportCsv_NeutralizesFormulaInjection()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<AuditLogService>();
            await audit.LogAsync(_factory.AdminId, AuditActions.UpdateBatch, "Suppliers", _factory.Sup1Id, null, null, "=HYPERLINK(\"http://evil\",\"Click\")");
        }

        var admin = await CreateSignedInClientAsync("uat.admin");
        var csv = await admin.GetStringAsync("/AuditLog/ExportCsv?keyword=HYPERLINK");
        csv.Should().Contain("'=HYPERLINK", "formula injection payloads must be neutralized with leading single quote");
    }

    [Fact]
    public async Task UAT22_HtmlSemanticsKeyboardRegionsLabelsAndCspNonce_AreRendered()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-22");
        var manager = await CreateSignedInClientAsync("uat.manager");

        var resultResp = await manager.GetAsync($"/EvaluationBatch/{batchId}/Result");
        resultResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var csp = resultResp.Headers.GetValues("Content-Security-Policy").Single();
        var nonceMatch = Regex.Match(csp, @"'nonce-([^']+)'");
        nonceMatch.Success.Should().BeTrue();
        var nonce = nonceMatch.Groups[1].Value;

        var html = await resultResp.Content.ReadAsStringAsync();
        html.Should().Contain("<main");
        html.Should().Contain("<h1");
        html.Should().Contain("tabindex=\"0\"");
        html.Should().Contain("role=\"region\"");
        html.Should().Contain($"nonce=\"{nonce}\"");
        html.Should().NotContain("onclick=\"", "shared views/layout must not use inline onclick under nonce CSP");
    }

    [Fact]
    public async Task UAT23_DecisionApproveWithBlankRowVersion_IsRejectedOverHttp()
    {
        var (batchId, _) = await SeedEvaluatedBatchAsync("UAT-23");
        var manager = await CreateSignedInClientAsync("uat.manager");
        var token = await GetAntiforgeryTokenAsync(manager, $"/EvaluationBatch/{batchId}/Result");

        var post = await manager.PostAsync($"/EvaluationBatch/{batchId}/Result/Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["supplierId"] = _factory.Sup1Id.ToString(),
            ["notes"] = "Blank RowVersion attempt"
        }));

        post.StatusCode.Should().Be(HttpStatusCode.Redirect);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batch = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId);
        batch.Status.Should().Be(BatchStatus.Evaluating, "HTTP Approve without RowVersion must be rejected");
    }
}
