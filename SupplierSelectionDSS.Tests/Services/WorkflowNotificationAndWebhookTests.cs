using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class WorkflowNotificationAndWebhookTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public WorkflowNotificationAndWebhookTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("Phase4NotifWebhook_" + Guid.NewGuid())
            .Options;
        _context = new ApplicationDbContext(options);
        SeedWorkflowStates();
    }

    public void Dispose() => _context.Dispose();

    private void SeedWorkflowStates()
    {
        var staff = new User
        {
            UserId = 1,
            Username = "staff1",
            PasswordHash = "hash",
            FullName = "Staff User",
            Role = UserRole.PurchasingStaff,
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var expert = new User
        {
            UserId = 2,
            Username = "expert1",
            PasswordHash = "hash",
            FullName = "Expert User",
            Role = UserRole.Expert,
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var group = new ProductGroup
        {
            GroupId = 1,
            GroupCode = "G1",
            GroupName = "Motors",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var s1 = new Supplier { SupplierId = 1, SupplierCode = "S1", SupplierName = "Sup1", Status = "Active", CreatedAt = DateTime.UtcNow };
        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C1", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Status = "Active", CreatedAt = DateTime.UtcNow };

        var draftBatch = new EvaluationBatch
        {
            BatchId = 1,
            BatchCode = "EB-DRAFT",
            BatchName = "Draft Need Start",
            GroupId = 1,
            Status = BatchStatus.Draft,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddHours(-3)
        };

        var needScoringAndAhpBatch = new EvaluationBatch
        {
            BatchId = 2,
            BatchCode = "EB-AHP",
            BatchName = "Needs Score And AHP",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddHours(-2)
        };
        needScoringAndAhpBatch.Suppliers.Add(s1);
        needScoringAndAhpBatch.Criteria.Add(c1);

        var readyForApprovalBatch = new EvaluationBatch
        {
            BatchId = 3,
            BatchCode = "EB-DECIDE",
            BatchName = "TOPSIS Done Awaiting Manager",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddHours(-1),
            Ahpresult = new Ahpresult { AhpresultId = 1, BatchId = 3, IsConsistent = true, Crvalue = 0.02m, CalculatedAt = DateTime.UtcNow },
            TopsisResults = { new TopsisResult { ResultId = 1, BatchId = 3, SupplierId = 1, RankNo = 1, ClosenessCoefficient = 0.85m, CalculatedAt = DateTime.UtcNow } }
        };
        readyForApprovalBatch.Suppliers.Add(s1);
        readyForApprovalBatch.Criteria.Add(c1);

        var assignment = new AhpevaluatorAssignment
        {
            AssignmentId = 1,
            BatchId = 2,
            UserId = 2,
            ExpertWeight = 1.0m,
            Status = GroupAHPService.StatusAssigned,
            AssignedAt = DateTime.UtcNow
        };

        _context.Users.AddRange(staff, expert);
        _context.ProductGroups.Add(group);
        _context.Suppliers.Add(s1);
        _context.Criteria.Add(c1);
        _context.EvaluationBatches.AddRange(draftBatch, needScoringAndAhpBatch, readyForApprovalBatch);
        _context.AhpevaluatorAssignments.Add(assignment);
        _context.SaveChanges();
    }

    [Fact]
    public async Task GetPendingNotificationsAsync_ReturnsRoleFilteredActionableItems()
    {
        var svc = new WorkflowNotificationService(_context);

        var staffFeed = await svc.GetPendingNotificationsAsync(1, UserRole.PurchasingStaff);
        staffFeed.Items.Should().Contain(i => i.Category == "Draft" && i.TargetUrl == "/EvaluationBatch/Details/1");
        staffFeed.Items.Should().Contain(i => i.Category == "Scoring" && i.TargetUrl == "/EvaluationBatch/2/Evaluation");
        staffFeed.Items.Should().NotContain(i => i.Category == "Approval");

        var expertFeed = await svc.GetPendingNotificationsAsync(2, UserRole.Expert);
        expertFeed.Items.Should().Contain(i => i.Category == "AHP" && i.TargetUrl == "/EvaluationBatch/2/AHP");
        expertFeed.Items.Should().Contain(i => i.Category == "GroupAHP" && i.TargetUrl == "/EvaluationBatch/2/AHP");
        expertFeed.Items.Should().NotContain(i => i.Category == "Draft");

        var managerFeed = await svc.GetPendingNotificationsAsync(99, UserRole.Manager);
        managerFeed.Items.Should().ContainSingle(i => i.Category == "Approval" && i.TargetUrl == "/EvaluationBatch/3/Result");
    }

    [Fact]
    public void ComputeHmacSha256Signature_IsDeterministicSha256Hex()
    {
        var sig1 = OutboundWebhookDispatcher.ComputeHmacSha256Signature(
            "whsec_test_123",
            "1734220800",
            "{\"eventType\":\"batch.started\"}");
        var sig2 = OutboundWebhookDispatcher.ComputeHmacSha256Signature(
            "whsec_test_123",
            "1734220800",
            "{\"eventType\":\"batch.started\"}");

        sig1.Should().StartWith("sha256=");
        sig1.Length.Should().Be("sha256=".Length + 64);
        sig1.Should().Be(sig2);
    }

    [Fact]
    public async Task DispatchAsync_RespectsDisabledFlagAndSignsEnabledRequestsSafely()
    {
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(OutboundWebhookDispatcher.ClientName))
            .Returns(() => new HttpClient(handler, disposeHandler: false));

        var disabledDispatcher = new OutboundWebhookDispatcher(
            factoryMock.Object,
            Options.Create(new WebhookOptions
            {
                Enabled = false,
                EndpointUrls = { "https://hooks.example.test/dss" },
                SigningSecret = "secret"
            }));

        await disabledDispatcher.DispatchAsync("batch.started", new { batchId = 1 });
        handler.Requests.Should().BeEmpty();

        var enabledDispatcher = new OutboundWebhookDispatcher(
            factoryMock.Object,
            Options.Create(new WebhookOptions
            {
                Enabled = true,
                EndpointUrls = { "https://hooks.example.test/dss" },
                SigningSecret = "phase4_secret_key"
            }));

        await enabledDispatcher.DispatchAsync("decision.approved", new { batchId = 5, status = "Completed" });

        handler.Requests.Should().ContainSingle();
        var req = handler.Requests[0];
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.ToString().Should().Be("https://hooks.example.test/dss");
        req.Headers.GetValues("X-DSS-Event").Should().ContainSingle("decision.approved");
        var ts = req.Headers.GetValues("X-DSS-Timestamp").Single();
        var actualSig = req.Headers.GetValues("X-DSS-Signature-256").Single();
        var body = handler.RequestBodies[0];

        actualSig.Should().Be(OutboundWebhookDispatcher.ComputeHmacSha256Signature("phase4_secret_key", ts, body));

        // Failing remote target must never break business workflow
        var failingHandler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        factoryMock.Setup(f => f.CreateClient(OutboundWebhookDispatcher.ClientName))
            .Returns(() => new HttpClient(failingHandler, disposeHandler: false));

        var resilientAct = async () => await enabledDispatcher.DispatchAsync("topsis.calculated", new { batchId = 5 });
        await resilientAct.Should().NotThrowAsync();
    }

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> RequestBodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            RequestBodies.Add(request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty);
            return _responder(request);
        }
    }
}
