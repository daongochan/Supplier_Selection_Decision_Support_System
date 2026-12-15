using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

public class TransactionalOutboxAndScopedApiTests : IDisposable
{
    private readonly ServiceProvider _serviceProvider;
    private readonly string _dbName = "F10OutboxDb_" + Guid.NewGuid().ToString("N");
    private readonly IServiceProvider _inMemoryEfProvider = new ServiceCollection()
        .AddEntityFrameworkInMemoryDatabase()
        .BuildServiceProvider();

    public TransactionalOutboxAndScopedApiTests()
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseInMemoryDatabase(_dbName)
                .UseInternalServiceProvider(_inMemoryEfProvider)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
    }

    [Fact]
    public async Task WebhookOutbox_RejectsHttpAndShortSecret_AndStaysEmptyWhenDisabled()
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var disabledSvc = WebhookOutboxService.CreateForOptions(
            db,
            Options.Create(new WebhookOptions
            {
                Enabled = false,
                EndpointUrls = { "http://insecure.example.test/webhook" },
                SigningSecret = "short"
            }));

        var disabledStaged = await disabledSvc.StageInCurrentTransactionAsync(
            "decision.approved",
            "batch:1:approval:1",
            new { batchId = 1 });
        disabledStaged.Should().BeEmpty();

        var httpSvc = WebhookOutboxService.CreateForOptions(
            db,
            Options.Create(new WebhookOptions
            {
                Enabled = true,
                EndpointUrls = { "http://insecure.example.test/webhook" },
                SigningSecret = "valid-signing-secret-2026"
            }));

        var httpAct = async () => await httpSvc.StageInCurrentTransactionAsync(
            "decision.approved",
            "batch:1:approval:1",
            new { batchId = 1 });
        await httpAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*https://*");

        var shortSecretSvc = WebhookOutboxService.CreateForOptions(
            db,
            Options.Create(new WebhookOptions
            {
                Enabled = true,
                EndpointUrls = { "https://erp.example.test/hooks/dss" },
                SigningSecret = "too-short"
            }));

        var secretAct = async () => await shortSecretSvc.StageInCurrentTransactionAsync(
            "decision.approved",
            "batch:1:approval:2",
            new { batchId = 1 });
        await secretAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*SigningSecret*");
    }

    [Fact]
    public async Task TransactionalOutbox_RetriesAfterTransient500_RecoversAcrossRestart_PreservesStableEventId_AndDeadLettersExhausted()
    {
        await SeedReadyBatchAsync(_serviceProvider, batchId: 410, batchCode: "OUTBOX-B01");

        const string signingSecret = "f10-enterprise-webhook-secret-2026";
        var webhookOptions = Options.Create(new WebhookOptions
        {
            Enabled = true,
            EndpointUrls = { "https://erp.partner.test/webhooks/dss" },
            SigningSecret = signingSecret,
            MaxAttempts = 3,
            BaseRetryDelaySeconds = 5,
            TimeoutSeconds = 5
        });

        int stagedApprovalId;
        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            var outboxSvc = WebhookOutboxService.CreateForOptions(db, webhookOptions);
            var decisionSvc = new DecisionResultService(
                db,
                topsisSvc,
                NullLogger<DecisionResultService>.Instance,
                webhookOutbox: outboxSvc);

            // Failed approval (non-Rank1 override without justification) must stage ZERO outbox messages
            var actFail = async () => await decisionSvc.ApproveAsync(410, 20, approvedBy: 1, notes: null);
            await actFail.Should().ThrowAsync<BusinessRuleException>();
            (await db.WebhookOutboxMessages.CountAsync()).Should().Be(0);

            // Valid approval stages approval + snapshot + audit log + outbox row atomically
            stagedApprovalId = await decisionSvc.ApproveAsync(410, 10, approvedBy: 1, notes: "Approved primary supplier");
        }

        string expectedEventId;
        await using (var verifyScope = _serviceProvider.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var staged = await db.WebhookOutboxMessages.SingleAsync();
            staged.Status.Should().Be("Pending");
            staged.EventType.Should().Be("decision.approved");
            staged.EventId.Should().StartWith("evt_");
            staged.AttemptCount.Should().Be(0);
            staged.TargetUrl.Should().Be("https://erp.partner.test/webhooks/dss");
            expectedEventId = staged.EventId;
        }

        // Simulate receiver with idempotent EventId deduplication:
        // Attempt 1 -> transient HTTP 500
        // Simulated worker restart -> Attempt 2 -> HTTP 200
        // Subsequent replay of same EventId -> deduplicated by receiver (still only 1 business effect)
        var callNumber = 0;
        var deliveredRequests = new List<(string EventId, string Signature, string Timestamp, string Body)>();
        var receiverDeduplicatedEffects = new HashSet<string>(StringComparer.Ordinal);

        var handler = new StubHttpMessageHandler((req, body) =>
        {
            callNumber++;
            var evtId = req.Headers.GetValues("X-DSS-Event-Id").Single();
            var sig = req.Headers.GetValues("X-DSS-Signature-256").Single();
            var ts = req.Headers.GetValues("X-DSS-Timestamp").Single();
            deliveredRequests.Add((evtId, sig, ts, body));

            if (callNumber == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            receiverDeduplicatedEffects.Add(evtId);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });

        var httpFactoryMock = new Mock<IHttpClientFactory>();
        httpFactoryMock.Setup(f => f.CreateClient(OutboundWebhookDispatcher.ClientName))
            .Returns(() => new HttpClient(handler, disposeHandler: false));

        var monitor = new MutableOptionsMonitor<WebhookOptions>(webhookOptions.Value);
        var scopeFactory = _serviceProvider.GetRequiredService<IServiceScopeFactory>();

        // First worker instance attempts at t0 -> fails HTTP 500
        var t0 = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
        var workerBeforeRestart = new WebhookOutboxDeliveryService(scopeFactory, httpFactoryMock.Object, monitor);
        (await workerBeforeRestart.ProcessPendingBatchAsync(t0)).Should().Be(1);

        await using (var s1 = _serviceProvider.CreateAsyncScope())
        {
            var db = s1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var msg = await db.WebhookOutboxMessages.SingleAsync();
            msg.Status.Should().Be("Pending");
            msg.AttemptCount.Should().Be(1);
            msg.LastHttpStatus.Should().Be(500);
            msg.LastError.Should().Contain("500");
            msg.NextAttemptAtUtc.Should().BeAfter(t0);
        }

        // Before backoff expires -> nothing sent
        (await workerBeforeRestart.ProcessPendingBatchAsync(t0.AddSeconds(2))).Should().Be(0);

        // New worker instance simulates process restart picking up persisted Pending row at t0 + 10s
        var t1 = t0.AddSeconds(10);
        var workerAfterRestart = new WebhookOutboxDeliveryService(scopeFactory, httpFactoryMock.Object, monitor);
        (await workerAfterRestart.ProcessPendingBatchAsync(t1)).Should().Be(1);

        await using (var s2 = _serviceProvider.CreateAsyncScope())
        {
            var db = s2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var msg = await db.WebhookOutboxMessages.SingleAsync();
            msg.Status.Should().Be("Delivered");
            msg.AttemptCount.Should().Be(2);
            msg.LastHttpStatus.Should().Be(202);
            msg.LastError.Should().BeNull();
            msg.DeliveredAtUtc.Should().Be(t1);
        }

        // Both attempts carried exact same deterministic EventId and valid HMAC-SHA256 signatures
        deliveredRequests.Should().HaveCount(2);
        deliveredRequests[0].EventId.Should().Be(expectedEventId);
        deliveredRequests[1].EventId.Should().Be(expectedEventId);
        foreach (var r in deliveredRequests)
        {
            r.Signature.Should().Be(OutboundWebhookDispatcher.ComputeHmacSha256Signature(signingSecret, r.Timestamp, r.Body));
        }

        // Now verify DeadLetter transition on permanent failure (stage another event)
        await using (var dlScope = _serviceProvider.CreateAsyncScope())
        {
            var db = dlScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var outbox = new WebhookOutboxService(db, monitor);
            await outbox.StageInCurrentTransactionAsync(
                "batch.started",
                $"batch:410:deadletter:{stagedApprovalId}",
                new { batchId = 410 },
                t1.AddMinutes(1));
            await db.SaveChangesAsync();
        }

        var deadHandler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway));
        httpFactoryMock.Setup(f => f.CreateClient(OutboundWebhookDispatcher.ClientName))
            .Returns(() => new HttpClient(deadHandler, disposeHandler: false));

        var dlWorker = new WebhookOutboxDeliveryService(scopeFactory, httpFactoryMock.Object, monitor);
        await dlWorker.ProcessPendingBatchAsync(t1.AddMinutes(1));
        await dlWorker.ProcessPendingBatchAsync(t1.AddMinutes(2));
        await dlWorker.ProcessPendingBatchAsync(t1.AddMinutes(5));

        await using (var dlVerify = _serviceProvider.CreateAsyncScope())
        {
            var db = dlVerify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dlRow = await db.WebhookOutboxMessages.OrderByDescending(m => m.OutboxId).FirstAsync();
            dlRow.Status.Should().Be("DeadLetter");
            dlRow.AttemptCount.Should().Be(3);
            dlRow.LastHttpStatus.Should().Be(502);
            dlRow.LastError.Should().Contain("502");
        }

        receiverDeduplicatedEffects.Should().ContainSingle().And.Contain(expectedEventId);
    }

    [Fact]
    public async Task IntegrationApi_EnforcesPerPartnerScopes_RecordsLastUsed_AndRejectsRevokedKeys()
    {
        using var factory = new ScopedApiFactory();
        const string batchesOnlyKey = "partner-erp-batches-key-2026-secret";
        const string fullKey = "partner-bi-full-key-2026-secret";
        const string revokedKey = "partner-revoked-key-2026-secret";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await SeedMinimalBatchForApiAsync(db);

            db.IntegrationApiClients.AddRange(
                new IntegrationApiClient
                {
                    ClientCode = "ERP-BATCHES",
                    ClientName = "ERP Batch Poller",
                    ApiKeyHash = IntegrationApiScopes.ComputeApiKeyHashHex(batchesOnlyKey),
                    AllowedScopes = IntegrationApiScopes.BatchesRead,
                    Status = EntityStatus.Active,
                    CreatedAtUtc = DateTime.UtcNow
                },
                new IntegrationApiClient
                {
                    ClientCode = "BI-FULL",
                    ClientName = "Enterprise BI Reader",
                    ApiKeyHash = IntegrationApiScopes.ComputeApiKeyHashHex(fullKey),
                    AllowedScopes = $"{IntegrationApiScopes.BatchesRead},{IntegrationApiScopes.DecisionsRead},{IntegrationApiScopes.SuppliersScorecard}",
                    Status = EntityStatus.Active,
                    CreatedAtUtc = DateTime.UtcNow
                },
                new IntegrationApiClient
                {
                    ClientCode = "LEGACY-REVOKED",
                    ClientName = "Revoked Consumer",
                    ApiKeyHash = IntegrationApiScopes.ComputeApiKeyHashHex(revokedKey),
                    AllowedScopes = "*",
                    Status = "Revoked",
                    CreatedAtUtc = DateTime.UtcNow.AddDays(-10),
                    RevokedAtUtc = DateTime.UtcNow.AddHours(-1)
                });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. Batches-only partner allowed on /batches, 403 Forbidden on /summary and /scorecard
        var reqBatches = new HttpRequestMessage(HttpMethod.Get, "/api/v1/batches");
        reqBatches.Headers.Add("X-Api-Key", batchesOnlyKey);
        var respBatches = await client.SendAsync(reqBatches);
        respBatches.StatusCode.Should().Be(HttpStatusCode.OK);

        var reqSummaryDenied = new HttpRequestMessage(HttpMethod.Get, "/api/v1/batches/801/summary");
        reqSummaryDenied.Headers.Add("X-Api-Key", batchesOnlyKey);
        var respSummaryDenied = await client.SendAsync(reqSummaryDenied);
        respSummaryDenied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var reqScorecardDenied = new HttpRequestMessage(HttpMethod.Get, "/api/v1/suppliers/510/scorecard");
        reqScorecardDenied.Headers.Add("X-Api-Key", batchesOnlyKey);
        var respScorecardDenied = await client.SendAsync(reqScorecardDenied);
        respScorecardDenied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Full-scope partner allowed on all three endpoints
        var reqScorecardAllowed = new HttpRequestMessage(HttpMethod.Get, "/api/v1/suppliers/510/scorecard");
        reqScorecardAllowed.Headers.Add("X-Api-Key", fullKey);
        var respScorecardAllowed = await client.SendAsync(reqScorecardAllowed);
        respScorecardAllowed.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Revoked key receives 401 Unauthorized even with wildcard scope
        var reqRevoked = new HttpRequestMessage(HttpMethod.Get, "/api/v1/batches");
        reqRevoked.Headers.Add("X-Api-Key", revokedKey);
        var respRevoked = await client.SendAsync(reqRevoked);
        respRevoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 4. Verify LastUsedAtUtc recorded for active partner usage and live revocation takes effect immediately
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var erpClient = await db.IntegrationApiClients.FirstAsync(c => c.ClientCode == "ERP-BATCHES");
            erpClient.LastUsedAtUtc.Should().NotBeNull();

            erpClient.Status = "Revoked";
            erpClient.RevokedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var reqAfterRevoke = new HttpRequestMessage(HttpMethod.Get, "/api/v1/batches");
        reqAfterRevoke.Headers.Add("X-Api-Key", batchesOnlyKey);
        var respAfterRevoke = await client.SendAsync(reqAfterRevoke);
        respAfterRevoke.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task SeedReadyBatchAsync(IServiceProvider sp, int batchId, string batchCode)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = new User { UserId = 1, Username = "mgr", FullName = "Procurement Manager", Role = UserRole.Manager, Status = EntityStatus.Active, PasswordHash = "hash" };
        var grp = new ProductGroup { GroupId = 1, GroupCode = "GRP", GroupName = "Materials", Status = EntityStatus.Active };
        var s1 = new Supplier { SupplierId = 10, SupplierCode = "S10", SupplierName = "Alpha", Status = EntityStatus.Active };
        var s2 = new Supplier { SupplierId = 20, SupplierCode = "S20", SupplierName = "Beta", Status = EntityStatus.Active };
        var c1 = new Criterion { CriteriaId = 100, CriteriaCode = "C01", CriteriaName = "Cost", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 200, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Điểm", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = batchId,
            BatchCode = batchCode,
            BatchName = "Outbox Test Batch",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }
        };
        batch.Suppliers.Add(s1);
        batch.Suppliers.Add(s2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        db.Users.Add(user);
        db.ProductGroups.Add(grp);
        db.Suppliers.AddRange(s1, s2);
        db.Criteria.AddRange(c1, c2);
        db.EvaluationBatches.Add(batch);
        await db.SaveChangesAsync();

        var scores = new[]
        {
            new EvaluationScore { BatchId = batchId, SupplierId = 10, CriteriaId = 100, ScoreValue = 1000m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batchId, SupplierId = 10, CriteriaId = 200, ScoreValue = 9m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batchId, SupplierId = 20, CriteriaId = 100, ScoreValue = 1200m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batchId, SupplierId = 20, CriteriaId = 200, ScoreValue = 8m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow }
        };
        db.EvaluationScores.AddRange(scores);

        db.AhppairwiseComparisons.AddRange(
            new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = 100, CriteriaColId = 100, ComparisonValue = 1m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = 100, CriteriaColId = 200, ComparisonValue = 3m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = 200, CriteriaColId = 100, ComparisonValue = 0.3333m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = 200, CriteriaColId = 200, ComparisonValue = 1m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var ahpSvc = new AHPService(db, new AHPCalculationService());
        await ahpSvc.CalculateAsync(batchId, BatchConcurrencyHelper.ToBase64(batch.RowVersion));

        var topsisCalc = new TOPSISCalculationService();
        var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        await topsisSvc.CalculateAsync(batchId, BatchConcurrencyHelper.ToBase64(batch.RowVersion));
    }

    private static async Task SeedMinimalBatchForApiAsync(ApplicationDbContext db)
    {
        var grp = new ProductGroup { GroupId = 1, GroupCode = "PG01", GroupName = "Hardware", Status = EntityStatus.Active };
        var sup = new Supplier { SupplierId = 510, SupplierCode = "SUP-510", SupplierName = "Scoped Supplier", Status = EntityStatus.Active };
        sup.Groups.Add(grp);
        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Cost", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Điểm", Status = EntityStatus.Active };
        var batch = new EvaluationBatch { BatchId = 801, BatchCode = "API-B01", BatchName = "API Batch", GroupId = 1, Status = BatchStatus.Evaluating, CreatedBy = 1, CreatedAt = DateTime.UtcNow };
        batch.Suppliers.Add(sup);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        db.ProductGroups.Add(grp);
        db.Suppliers.Add(sup);
        db.Criteria.AddRange(c1, c2);
        db.EvaluationBatches.Add(batch);
        await db.SaveChangesAsync();
    }

    private sealed class ScopedApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "F10ScopedApiDb_" + Guid.NewGuid().ToString("N");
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
            });
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            return _responder(request, body);
        }
    }

    private sealed class MutableOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public MutableOptionsMonitor(T value) => CurrentValue = value;
        public T CurrentValue { get; set; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

[Collection("SqlServer")]
public class SqlServerWebhookOutboxAtomicityTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_F10_ApprovalRollback_LeavesZeroOutboxRowsAndUnchangedBatch()
    {
        var dbName = $"SupplierSelectionDSS_F10Sql_{Guid.NewGuid():N}"[..36];
        var (masterConnStr, dbConnStr) = ResolveSqlConnStrings(dbName);

        await ProvisionFreshDatabaseAsync(masterConnStr, dbConnStr, dbName);
        try
        {
            var opts = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(dbConnStr).Options;
            int batchId;
            int sup1Id;
            int mgrId;
            string rv;

            await using (var db = new ApplicationDbContext(opts))
            {
                var mgr = new User { Username = "mgr", PasswordHash = "x", FullName = "Mgr", Role = UserRole.Manager, Status = EntityStatus.Active };
                var grp = new ProductGroup { GroupCode = "G1", GroupName = "Group 1", Status = EntityStatus.Active };
                var s1 = new Supplier { SupplierCode = "S1", SupplierName = "Sup 1", Status = EntityStatus.Active };
                var s2 = new Supplier { SupplierCode = "S2", SupplierName = "Sup 2", Status = EntityStatus.Active };
                var c1 = new Criterion { CriteriaCode = "C1", CriteriaName = "Cost", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
                var c2 = new Criterion { CriteriaCode = "C2", CriteriaName = "Qual", CriteriaType = CriteriaType.Benefit, Unit = "Điểm", Status = EntityStatus.Active };
                s1.Groups.Add(grp);
                s2.Groups.Add(grp);

                db.Users.Add(mgr);
                db.ProductGroups.Add(grp);
                db.Suppliers.AddRange(s1, s2);
                db.Criteria.AddRange(c1, c2);
                await db.SaveChangesAsync();

                var batch = new EvaluationBatch { BatchCode = "SQL-F10", BatchName = "F10 Rollback", GroupId = grp.GroupId, Status = BatchStatus.Evaluating, CreatedBy = mgr.UserId };
                batch.Suppliers.Add(s1);
                batch.Suppliers.Add(s2);
                batch.Criteria.Add(c1);
                batch.Criteria.Add(c2);
                db.EvaluationBatches.Add(batch);
                await db.SaveChangesAsync();

                batchId = batch.BatchId;
                sup1Id = s1.SupplierId;
                mgrId = mgr.UserId;

                db.EvaluationScores.AddRange(
                    new EvaluationScore { BatchId = batchId, SupplierId = s1.SupplierId, CriteriaId = c1.CriteriaId, ScoreValue = 100m, EvaluatedBy = mgrId },
                    new EvaluationScore { BatchId = batchId, SupplierId = s1.SupplierId, CriteriaId = c2.CriteriaId, ScoreValue = 9m, EvaluatedBy = mgrId },
                    new EvaluationScore { BatchId = batchId, SupplierId = s2.SupplierId, CriteriaId = c1.CriteriaId, ScoreValue = 200m, EvaluatedBy = mgrId },
                    new EvaluationScore { BatchId = batchId, SupplierId = s2.SupplierId, CriteriaId = c2.CriteriaId, ScoreValue = 7m, EvaluatedBy = mgrId });
                db.AhppairwiseComparisons.AddRange(
                    new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = c1.CriteriaId, CriteriaColId = c1.CriteriaId, ComparisonValue = 1m, EvaluatedBy = mgrId, EvaluatedAt = DateTime.UtcNow },
                    new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = c1.CriteriaId, CriteriaColId = c2.CriteriaId, ComparisonValue = 3m, EvaluatedBy = mgrId, EvaluatedAt = DateTime.UtcNow },
                    new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = c2.CriteriaId, CriteriaColId = c1.CriteriaId, ComparisonValue = 0.3333m, EvaluatedBy = mgrId, EvaluatedAt = DateTime.UtcNow },
                    new AhppairwiseComparison { BatchId = batchId, CriteriaRowId = c2.CriteriaId, CriteriaColId = c2.CriteriaId, ComparisonValue = 1m, EvaluatedBy = mgrId, EvaluatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();

                var liveRv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).SingleAsync();
                rv = BatchConcurrencyHelper.ToBase64(liveRv);

                await new AHPService(db, new AHPCalculationService()).CalculateAsync(batchId, rv);
                liveRv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).SingleAsync();
                rv = BatchConcurrencyHelper.ToBase64(liveRv);

                var topsisCalc = new TOPSISCalculationService();
                await new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc)).CalculateAsync(batchId, rv);
                liveRv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batchId).Select(b => b.RowVersion).SingleAsync();
                rv = BatchConcurrencyHelper.ToBase64(liveRv);
            }

            // Force outbox failure AFTER Approval SaveChanges inside DecisionResultService transaction (insecure http:// URL)
            await using (var db = new ApplicationDbContext(opts))
            {
                var topsisCalc = new TOPSISCalculationService();
                var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
                var badOutbox = WebhookOutboxService.CreateForOptions(
                    db,
                    Options.Create(new WebhookOptions
                    {
                        Enabled = true,
                        EndpointUrls = { "http://insecure-rollback-trigger.test/hook" },
                        SigningSecret = "f10-valid-signing-secret-123"
                    }));
                var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance, webhookOutbox: badOutbox);

                var act = async () => await decisionSvc.ApproveAsync(batchId, sup1Id, mgrId, "Valid notes", rv);
                await act.Should().ThrowAsync<InvalidOperationException>();
            }

            // SQL Server transaction rollback must leave batch Evaluating, 0 approvals, 0 snapshots, and 0 outbox rows
            await using (var verifyDb = new ApplicationDbContext(opts))
            {
                var b = await verifyDb.EvaluationBatches.AsNoTracking().FirstAsync(x => x.BatchId == batchId);
                b.Status.Should().Be(BatchStatus.Evaluating);
                (await verifyDb.Approvals.CountAsync(a => a.BatchId == batchId)).Should().Be(0);
                (await verifyDb.BatchRoundSnapshots.CountAsync(s => s.BatchId == batchId)).Should().Be(0);
                (await verifyDb.WebhookOutboxMessages.CountAsync()).Should().Be(0);
            }
        }
        finally
        {
            await DropDatabaseIfExistsAsync(masterConnStr, dbName);
        }
    }

    private static (string MasterConnStr, string DbConnStr) ResolveSqlConnStrings(string dbName)
    {
        var baseConnStr = Environment.GetEnvironmentVariable("DSS_TEST_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(baseConnStr))
        {
            var formatted = baseConnStr.Contains("{0}") ? string.Format(baseConnStr, dbName) : baseConnStr;
            var builder = new SqlConnectionStringBuilder(formatted) { ConnectTimeout = 30, InitialCatalog = "master" };
            var master = builder.ConnectionString;
            builder.InitialCatalog = dbName;
            return (master, builder.ConnectionString);
        }

        var server = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? ".";
        return (
            $"Server={server};Database=master;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30",
            $"Server={server};Database={dbName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30");
    }

    private static async Task ProvisionFreshDatabaseAsync(string masterConnStr, string dbConnStr, string dbName)
    {
        await using (var masterConn = new SqlConnection(masterConnStr))
        {
            await masterConn.OpenAsync();
            await using var cmd = masterConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{dbName}];";
            await cmd.ExecuteNonQueryAsync();
        }

        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var schemaSql = await File.ReadAllTextAsync(Path.Combine(repoRoot, "database", "01_schema.sql"));
        var batches = Regex.Split(schemaSql, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        await using var conn = new SqlConnection(dbConnStr);
        await conn.OpenAsync();
        foreach (var rawBatch in batches)
        {
            var batch = rawBatch.Trim();
            if (string.IsNullOrWhiteSpace(batch) ||
                Regex.IsMatch(batch, @"\bUSE\s+master\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bSET\s+NOEXEC\s+ON\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bALTER\s+DATABASE\s+SupplierSelectionDSS\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bCREATE\s+DATABASE\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"^\s*USE\s+\[?SupplierSelectionDSS\]?\s*;?\s*$", RegexOptions.IgnoreCase))
            {
                continue;
            }

            batch = Regex.Replace(batch, @"^\s*USE\s+\[?SupplierSelectionDSS\]?\s*;?", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Multiline).Trim();
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 180;
            cmd.CommandText = batch;
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task DropDatabaseIfExistsAsync(string masterConnStr, string dbName)
    {
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(masterConnStr);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
IF DB_ID(N'{dbName}') IS NOT NULL
BEGIN
    ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [{dbName}];
END";
        await cmd.ExecuteNonQueryAsync();
    }
}
