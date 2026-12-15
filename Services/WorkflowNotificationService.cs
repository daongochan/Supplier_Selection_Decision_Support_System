using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;

namespace SupplierSelectionDSS.Services;

public class WorkflowNotificationItem
{
    public string Title { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public string Category { get; set; } = "Workflow";

    public string BadgeText { get; set; } = "Action";

    public string TargetUrl { get; set; } = "/EvaluationBatch";
}

public class WorkflowNotificationResult
{
    public int Count { get; set; }

    public List<WorkflowNotificationItem> Items { get; set; } = new();
}

public class WorkflowNotificationService
{
    private readonly ApplicationDbContext _context;

    public WorkflowNotificationService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<WorkflowNotificationResult> GetPendingNotificationsAsync(
        int? userId,
        string? role,
        int maxItems = 10)
    {
        var items = new List<WorkflowNotificationItem>();
        var isAdmin = string.Equals(role, UserRole.Administrator, StringComparison.OrdinalIgnoreCase);
        var isStaff = string.Equals(role, UserRole.PurchasingStaff, StringComparison.OrdinalIgnoreCase);
        var isExpert = string.Equals(role, UserRole.Expert, StringComparison.OrdinalIgnoreCase);
        var isManager = string.Equals(role, UserRole.Manager, StringComparison.OrdinalIgnoreCase);

        // 1. Draft batches awaiting Start Evaluation (Administrator / PurchasingStaff)
        if (isAdmin || isStaff)
        {
            var draftBatches = await _context.EvaluationBatches
                .AsNoTracking()
                .Where(b => b.Status == BatchStatus.Draft)
                .OrderByDescending(b => b.CreatedAt)
                .Take(4)
                .Select(b => new { b.BatchId, b.BatchCode, b.BatchName })
                .ToListAsync();

            foreach (var b in draftBatches)
            {
                items.Add(new WorkflowNotificationItem
                {
                    Title = $"Draft Ready: {b.BatchCode}",
                    Subtitle = $"{b.BatchName} is awaiting evaluation start.",
                    Category = "Draft",
                    BadgeText = "Start Batch",
                    TargetUrl = $"/EvaluationBatch/Details/{b.BatchId}"
                });
            }
        }

        // 2. Evaluating batches requiring role-specific progress
        var activeBatches = await _context.EvaluationBatches
            .AsNoTracking()
            .Where(b => b.Status == BatchStatus.Evaluating)
            .OrderByDescending(b => b.CreatedAt)
            .Take(12)
            .Select(b => new
            {
                b.BatchId,
                b.BatchCode,
                b.BatchName,
                SupplierCount = b.Suppliers.Count,
                CriteriaCount = b.Criteria.Count,
                ScoreCount = b.EvaluationScores.Count,
                HasConsistentAhp = b.Ahpresult != null && b.Ahpresult.IsConsistent,
                HasTopsis = b.TopsisResults.Any()
            })
            .ToListAsync();

        foreach (var b in activeBatches)
        {
            if ((isAdmin || isStaff) && b.ScoreCount < b.SupplierCount * Math.Max(1, b.CriteriaCount))
            {
                items.Add(new WorkflowNotificationItem
                {
                    Title = $"Scoring Pending: {b.BatchCode}",
                    Subtitle = $"{b.BatchName} ({b.ScoreCount}/{b.SupplierCount * b.CriteriaCount} cells filled).",
                    Category = "Scoring",
                    BadgeText = "Evaluation",
                    TargetUrl = $"/EvaluationBatch/{b.BatchId}/Evaluation"
                });
            }

            if ((isAdmin || isExpert) && !b.HasConsistentAhp)
            {
                items.Add(new WorkflowNotificationItem
                {
                    Title = $"AHP Consistency Pending: {b.BatchCode}",
                    Subtitle = $"{b.BatchName} requires CR <= 0.10 before TOPSIS.",
                    Category = "AHP",
                    BadgeText = "AHP Matrix",
                    TargetUrl = $"/EvaluationBatch/{b.BatchId}/AHP"
                });
            }

            if ((isAdmin || isExpert) && b.HasConsistentAhp && !b.HasTopsis &&
                b.ScoreCount >= b.SupplierCount * Math.Max(1, b.CriteriaCount))
            {
                items.Add(new WorkflowNotificationItem
                {
                    Title = $"Ready for TOPSIS: {b.BatchCode}",
                    Subtitle = $"{b.BatchName} has complete scores and consistent AHP weights.",
                    Category = "TOPSIS",
                    BadgeText = "Calculate",
                    TargetUrl = $"/EvaluationBatch/{b.BatchId}/TOPSIS"
                });
            }

            if ((isAdmin || isManager) && b.HasTopsis)
            {
                items.Add(new WorkflowNotificationItem
                {
                    Title = $"Awaiting Final Decision: {b.BatchCode}",
                    Subtitle = $"{b.BatchName} TOPSIS ranking is ready for committee approval.",
                    Category = "Approval",
                    BadgeText = "Review",
                    TargetUrl = $"/EvaluationBatch/{b.BatchId}/Result"
                });
            }
        }

        // 3. Assigned Group AHP duties for logged-in Expert
        if (userId.HasValue && (isExpert || isAdmin))
        {
            try
            {
                var pendingAssignments = await _context.AhpevaluatorAssignments
                    .AsNoTracking()
                    .Include(a => a.Batch)
                    .Where(a => a.UserId == userId.Value &&
                                a.Status != GroupAHPService.StatusSubmitted &&
                                a.Batch.Status == BatchStatus.Evaluating)
                    .Take(3)
                    .Select(a => new { a.BatchId, a.Batch.BatchCode, a.Status })
                    .ToListAsync();

                foreach (var a in pendingAssignments)
                {
                    items.Add(new WorkflowNotificationItem
                    {
                        Title = $"Committee Assignment: {a.BatchCode}",
                        Subtitle = $"Your personal Group AHP matrix status is '{a.Status}'.",
                        Category = "GroupAHP",
                        BadgeText = "Submit Matrix",
                        TargetUrl = $"/EvaluationBatch/{a.BatchId}/AHP"
                    });
                }
            }
            catch
            {
                // Ignore if optional Group AHP schema table is absent
            }
        }

        var bounded = items
            .GroupBy(i => (i.TargetUrl, i.Category))
            .Select(g => g.First())
            .Take(Math.Clamp(maxItems, 1, 25))
            .ToList();

        return new WorkflowNotificationResult
        {
            Count = bounded.Count,
            Items = bounded
        };
    }
}
