using System.Net;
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

namespace SupplierSelectionDSS.Tests.Services;

public class BatchEditAndCloneTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public BatchEditAndCloneTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("BatchEditCloneDb_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private (ProductGroup Group, List<Supplier> Suppliers, List<Criterion> Criteria) SeedMasterData()
    {
        if (!_context.Users.Any(u => u.UserId == 1))
        {
            _context.Users.Add(new User
            {
                UserId = 1,
                Username = "seed_staff",
                FullName = "Seed Staff",
                Role = UserRole.PurchasingStaff,
                Status = EntityStatus.Active,
                PasswordHash = "hash"
            });
        }

        var group = new ProductGroup
        {
            GroupId = 1,
            GroupCode = "GRP-01",
            GroupName = "Industrial Parts",
            Status = EntityStatus.Active
        };

        var sup1 = new Supplier { SupplierId = 1, SupplierCode = "SUP-01", SupplierName = "Alpha Co", Status = EntityStatus.Active };
        var sup2 = new Supplier { SupplierId = 2, SupplierCode = "SUP-02", SupplierName = "Beta Co", Status = EntityStatus.Active };
        var sup3 = new Supplier { SupplierId = 3, SupplierCode = "SUP-03", SupplierName = "Gamma Co", Status = EntityStatus.Active };
        var supInactive = new Supplier { SupplierId = 4, SupplierCode = "SUP-04", SupplierName = "Retired Co", Status = EntityStatus.Inactive };

        group.Suppliers.Add(sup1);
        group.Suppliers.Add(sup2);
        group.Suppliers.Add(sup3);
        group.Suppliers.Add(supInactive);

        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };
        var c3 = new Criterion { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Lead Time", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };
        var cInactive = new Criterion { CriteriaId = 4, CriteriaCode = "C04", CriteriaName = "Legacy Metric", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Inactive };

        _context.ProductGroups.Add(group);
        _context.Suppliers.AddRange(sup1, sup2, sup3, supInactive);
        _context.Criteria.AddRange(c1, c2, c3, cInactive);
        _context.SaveChanges();

        return (group, new List<Supplier> { sup1, sup2, sup3, supInactive }, new List<Criterion> { c1, c2, c3, cInactive });
    }

    [Fact]
    public async Task UpdateDraftAsync_ValidChanges_UpdatesScalarPropertiesAndCollections()
    {
        SeedMasterData();
        var service = new EvaluationBatchService(_context);

        var batchId = await service.CreateAsync(new EvaluationBatchCreateViewModel
        {
            BatchCode = "BAT-01",
            BatchName = "Initial Batch",
            Description = "Initial desc",
            GroupId = 1,
            SelectedSupplierIds = new List<int> { 1, 2 },
            SelectedCriteriaIds = new List<int> { 1, 2 }
        }, createdBy: 1);

        var editModel = await service.GetForEditAsync(batchId);
        editModel.Should().NotBeNull();
        var oldRowVersion = editModel!.RowVersion;

        editModel.BatchCode = "BAT-01-REV";
        editModel.BatchName = "Updated Batch Name";
        editModel.Description = "Updated desc";
        editModel.SelectedSupplierIds = new List<int> { 2, 3 };
        editModel.SelectedCriteriaIds = new List<int> { 1, 3 };

        await service.UpdateDraftAsync(editModel);

        var updated = await service.GetDetailAsync(batchId);
        updated.Should().NotBeNull();
        updated!.BatchCode.Should().Be("BAT-01-REV");
        updated.BatchName.Should().Be("Updated Batch Name");
        updated.Description.Should().Be("Updated desc");
        updated.Suppliers.Select(s => s.SupplierId).Should().BeEquivalentTo(new[] { 2, 3 });
        updated.Criteria.Select(c => c.CriteriaId).Should().BeEquivalentTo(new[] { 1, 3 });
        BatchConcurrencyHelper.ToBase64(updated.RowVersion).Should().NotBe(oldRowVersion);
    }

    [Fact]
    public async Task UpdateDraftAsync_NonDraftBatch_ThrowsBusinessRuleException()
    {
        SeedMasterData();
        var service = new EvaluationBatchService(_context);

        var batchId = await service.CreateAsync(new EvaluationBatchCreateViewModel
        {
            BatchCode = "BAT-02",
            BatchName = "Batch 2",
            GroupId = 1,
            SelectedSupplierIds = new List<int> { 1, 2 },
            SelectedCriteriaIds = new List<int> { 1, 2 }
        }, createdBy: 1);

        await service.StartAsync(batchId);

        var editModel = await service.GetForEditAsync(batchId);
        editModel!.BatchName = "Attempted Edit";

        var act = () => service.UpdateDraftAsync(editModel);
        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*Draft*");
    }

    [Fact]
    public async Task UpdateDraftAsync_StaleRowVersion_ThrowsConcurrencyConflict()
    {
        SeedMasterData();
        var service = new EvaluationBatchService(_context);

        var batchId = await service.CreateAsync(new EvaluationBatchCreateViewModel
        {
            BatchCode = "BAT-03",
            BatchName = "Batch 3",
            GroupId = 1,
            SelectedSupplierIds = new List<int> { 1, 2 },
            SelectedCriteriaIds = new List<int> { 1, 2 }
        }, createdBy: 1);

        var firstEditor = await service.GetForEditAsync(batchId);
        var secondEditor = await service.GetForEditAsync(batchId);

        firstEditor!.BatchName = "Winner Update";
        await service.UpdateDraftAsync(firstEditor);

        secondEditor!.BatchName = "Stale Update";
        var act = () => service.UpdateDraftAsync(secondEditor);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage($"*{BatchConcurrencyHelper.ConcurrencyConflictMessage}*");
    }

    [Fact]
    public async Task UpdateDraftAsync_DuplicateBatchCode_ThrowsBusinessRuleException()
    {
        SeedMasterData();
        var service = new EvaluationBatchService(_context);

        await service.CreateAsync(new EvaluationBatchCreateViewModel
        {
            BatchCode = "BAT-EXISTING",
            BatchName = "Batch Existing",
            GroupId = 1,
            SelectedSupplierIds = new List<int> { 1, 2 },
            SelectedCriteriaIds = new List<int> { 1, 2 }
        }, createdBy: 1);

        var targetId = await service.CreateAsync(new EvaluationBatchCreateViewModel
        {
            BatchCode = "BAT-TARGET",
            BatchName = "Batch Target",
            GroupId = 1,
            SelectedSupplierIds = new List<int> { 1, 2 },
            SelectedCriteriaIds = new List<int> { 1, 2 }
        }, createdBy: 1);

        var editModel = await service.GetForEditAsync(targetId);
        editModel!.BatchCode = "BAT-EXISTING";

        var act = () => service.UpdateDraftAsync(editModel);
        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public async Task BuildCloneViewModelAsync_FiltersInactiveEntities_AndGeneratesUniqueTruncatedCode()
    {
        var (group, suppliers, criteria) = SeedMasterData();

        var sourceBatch = new EvaluationBatch
        {
            BatchId = 50,
            BatchCode = "LONG-CODE-1234567890", // 20 chars
            BatchName = "Q4 Global Procurement Batch",
            Description = "Strategic sourcing",
            GroupId = group.GroupId,
            Status = BatchStatus.Completed,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }
        };
        sourceBatch.Suppliers.Add(suppliers[0]);
        sourceBatch.Suppliers.Add(suppliers[1]);
        sourceBatch.Suppliers.Add(suppliers[3]); // Inactive
        sourceBatch.Criteria.Add(criteria[0]);
        sourceBatch.Criteria.Add(criteria[1]);
        sourceBatch.Criteria.Add(criteria[3]); // Inactive

        _context.EvaluationBatches.Add(sourceBatch);
        await _context.SaveChangesAsync();

        var service = new EvaluationBatchService(_context);
        var clone1 = await service.BuildCloneViewModelAsync(50);

        clone1.Should().NotBeNull();
        clone1!.BatchCode.Length.Should().BeLessThanOrEqualTo(20);
        clone1.BatchCode.Should().EndWith("-COPY");
        clone1.BatchName.Should().Be("Q4 Global Procurement Batch (Copy)");
        clone1.GroupId.Should().Be(1);
        clone1.SelectedSupplierIds.Should().BeEquivalentTo(new[] { 1, 2 });
        clone1.SelectedCriteriaIds.Should().BeEquivalentTo(new[] { 1, 2 });
        clone1.ClonedFromBatchId.Should().Be(50);
        clone1.ClonedFromBatchCode.Should().Be("LONG-CODE-1234567890");
        clone1.CloneNotice.Should().Contain("inactive");

        // Persist clone1 and verify next clone increments cleanly to -C2
        await service.CreateAsync(clone1, createdBy: 1);
        var clone2 = await service.BuildCloneViewModelAsync(50);
        clone2!.BatchCode.Length.Should().BeLessThanOrEqualTo(20);
        clone2.BatchCode.Should().EndWith("-C2");
    }

    private sealed class RbacTestFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "BatchEditCloneRbac_" + Guid.NewGuid();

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

                var internalSp = new ServiceCollection()
                    .AddEntityFrameworkInMemoryDatabase()
                    .BuildServiceProvider();

                services.AddDbContext<ApplicationDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_dbName)
                        .UseInternalServiceProvider(internalSp)
                        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                });
            });
        }
    }

    private static async Task<HttpClient> LoginAsync(RbacTestFactory factory, string username, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var getLogin = await client.GetAsync("/Account/Login");
        var html = await getLogin.Content.ReadAsStringAsync();
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""|value=""([^""]+)""[^>]*name=""__RequestVerificationToken""", RegexOptions.IgnoreCase);
        var token = !string.IsNullOrEmpty(match.Groups[1].Value) ? match.Groups[1].Value : match.Groups[2].Value;

        var resp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Username"] = username,
            ["Password"] = password
        }));
        resp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return client;
    }

    [Fact]
    public async Task WebRbac_EditCloneAndDetailsButtons_MatchControllerPermissions()
    {
        await using var factory = new RbacTestFactory();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var hash = BCrypt.Net.BCrypt.HashPassword("Pass@123");
            db.Users.AddRange(
                new User { UserId = 1, Username = "staff_u", FullName = "Staff", Role = UserRole.PurchasingStaff, Status = EntityStatus.Active, PasswordHash = hash },
                new User { UserId = 2, Username = "expert_u", FullName = "Expert", Role = UserRole.Expert, Status = EntityStatus.Active, PasswordHash = hash },
                new User { UserId = 3, Username = "mgr_u", FullName = "Manager", Role = UserRole.Manager, Status = EntityStatus.Active, PasswordHash = hash }
            );

            var grp = new ProductGroup { GroupId = 1, GroupCode = "G1", GroupName = "Grp", Status = EntityStatus.Active };
            var s1 = new Supplier { SupplierId = 1, SupplierCode = "S1", SupplierName = "Sup1", Status = EntityStatus.Active };
            var s2 = new Supplier { SupplierId = 2, SupplierCode = "S2", SupplierName = "Sup2", Status = EntityStatus.Active };
            grp.Suppliers.Add(s1);
            grp.Suppliers.Add(s2);

            var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C1", CriteriaName = "Crit1", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
            var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C2", CriteriaName = "Crit2", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };

            var batch = new EvaluationBatch
            {
                BatchId = 1,
                BatchCode = "RBAC-01",
                BatchName = "Draft Batch",
                GroupId = 1,
                Status = BatchStatus.Draft,
                CreatedBy = 1,
                CreatedAt = DateTime.UtcNow,
                RowVersion = new byte[] { 1, 0, 0, 0, 0, 0, 0, 1 }
            };
            batch.Suppliers.Add(s1);
            batch.Suppliers.Add(s2);
            batch.Criteria.Add(c1);
            batch.Criteria.Add(c2);

            db.ProductGroups.Add(grp);
            db.Suppliers.AddRange(s1, s2);
            db.Criteria.AddRange(c1, c2);
            db.EvaluationBatches.Add(batch);
            await db.SaveChangesAsync();
        }

        var staffClient = await LoginAsync(factory, "staff_u", "Pass@123");
        var expertClient = await LoginAsync(factory, "expert_u", "Pass@123");
        var mgrClient = await LoginAsync(factory, "mgr_u", "Pass@123");

        // Route RBAC checks
        (await staffClient.GetAsync("/EvaluationBatch/Edit/1")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await staffClient.GetAsync("/EvaluationBatch/Clone/1")).StatusCode.Should().Be(HttpStatusCode.OK);

        var expertEdit = await expertClient.GetAsync("/EvaluationBatch/Edit/1");
        expertEdit.StatusCode.Should().Be(HttpStatusCode.Redirect);
        expertEdit.Headers.Location!.ToString().Should().Contain("AccessDenied");

        var mgrClone = await mgrClient.GetAsync("/EvaluationBatch/Clone/1");
        mgrClone.StatusCode.Should().Be(HttpStatusCode.Redirect);
        mgrClone.Headers.Location!.ToString().Should().Contain("AccessDenied");

        // Details.cshtml button visibility checks
        var staffDetails = await (await staffClient.GetAsync("/EvaluationBatch/Details/1")).Content.ReadAsStringAsync();
        staffDetails.Should().Contain("Edit Draft");
        staffDetails.Should().Contain("Clone Batch");
        staffDetails.Should().Contain("Start Evaluation");
        staffDetails.Should().NotContain("Cancel Batch");

        var expertDetails = await (await expertClient.GetAsync("/EvaluationBatch/Details/1")).Content.ReadAsStringAsync();
        expertDetails.Should().NotContain("Start Evaluation");
        expertDetails.Should().NotContain("Edit Draft");
        expertDetails.Should().NotContain("Cancel Batch");

        var mgrDetails = await (await mgrClient.GetAsync("/EvaluationBatch/Details/1")).Content.ReadAsStringAsync();
        mgrDetails.Should().Contain("Cancel Batch");
        mgrDetails.Should().NotContain("Start Evaluation");
        mgrDetails.Should().NotContain("Edit Draft");
    }
}
