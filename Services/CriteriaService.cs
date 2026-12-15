using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class CriteriaService
{
    private readonly ApplicationDbContext _context;

    public CriteriaService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<Criterion>> SearchAsync(
        string? keyword,
        string? type,
        string? status,
        int pageNumber = 1,
        int pageSize = 10)
    {
        var query = _context.Criteria
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            keyword = keyword.Trim();

            query = query.Where(x =>
                x.CriteriaCode.Contains(keyword) ||
                x.CriteriaName.Contains(keyword) ||
                (x.Description != null && x.Description.Contains(keyword)));
        }

        if (!string.IsNullOrWhiteSpace(type) &&
            !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
        {
            type = type.Trim();
            query = query.Where(x => x.CriteriaType == type);
        }

        if (!string.IsNullOrWhiteSpace(status) &&
            !string.Equals(status, "All", StringComparison.OrdinalIgnoreCase))
        {
            status = status.Trim();
            query = query.Where(x => x.Status == status);
        }

        query = query.OrderBy(x => x.CriteriaCode);

        return await PagedResult<Criterion>.CreateAsync(query, pageNumber, pageSize);
    }

    public async Task<(int Total, int Benefit, int Cost, int Active)> GetKpiSummaryAsync()
    {
        var total = await _context.Criteria.CountAsync();
        var benefit = await _context.Criteria.CountAsync(x => x.CriteriaType == CriteriaType.Benefit);
        var cost = await _context.Criteria.CountAsync(x => x.CriteriaType == CriteriaType.Cost);
        var active = await _context.Criteria.CountAsync(x => x.Status == EntityStatus.Active);

        return (total, benefit, cost, active);
    }

    public async Task<Criterion?> GetByIdAsync(int id)
    {
        return await _context.Criteria
            .FirstOrDefaultAsync(x => x.CriteriaId == id);
    }

    public async Task<bool> CriteriaCodeExistsAsync(
        string criteriaCode,
        int? excludeCriteriaId = null)
    {
        var normalizedCode = criteriaCode?.Trim();

        if (string.IsNullOrWhiteSpace(normalizedCode))
        {
            return false;
        }

        var query = _context.Criteria
            .AsNoTracking()
            .Where(x => x.CriteriaCode == normalizedCode);

        if (excludeCriteriaId.HasValue)
        {
            query = query.Where(x => x.CriteriaId != excludeCriteriaId.Value);
        }

        return await query.AnyAsync();
    }

    public async Task CreateAsync(Criterion criterion)
    {
        ArgumentNullException.ThrowIfNull(criterion);

        Normalize(criterion);
        Validate(criterion);

        if (await CriteriaCodeExistsAsync(criterion.CriteriaCode))
        {
            throw new InvalidOperationException("Criteria code already exists.");
        }

        criterion.Status = EntityStatus.Active;
        criterion.CreatedAt = DateTime.UtcNow;
        criterion.UpdatedAt = null;

        _context.Criteria.Add(criterion);
        await _context.SaveChangesAsync();
    }

    public async Task UpdateAsync(Criterion criterion)
    {
        ArgumentNullException.ThrowIfNull(criterion);

        Normalize(criterion);
        Validate(criterion);

        var existing = await _context.Criteria
            .FirstOrDefaultAsync(x => x.CriteriaId == criterion.CriteriaId);

        if (existing == null)
        {
            throw new KeyNotFoundException("Criterion not found.");
        }

        if (await CriteriaCodeExistsAsync(
                criterion.CriteriaCode,
                criterion.CriteriaId))
        {
            throw new InvalidOperationException("Criteria code already exists.");
        }

        var unitChanged = !string.Equals(
            existing.Unit?.Trim(),
            criterion.Unit?.Trim(),
            StringComparison.Ordinal);

        var typeChanged = !string.Equals(
            existing.CriteriaType,
            criterion.CriteriaType,
            StringComparison.Ordinal);

        if (unitChanged || typeChanged)
        {
            var isInUse = await IsUsedInEvaluationOrDecisionAsync(
                criterion.CriteriaId);

            if (isInUse)
            {
                var fieldName = typeChanged ? "criteria type" : "measurement unit";
                throw new InvalidOperationException(
                    $"Cannot change {fieldName} because the criterion is already used in evaluation data or DSS calculations.");
            }
        }

        existing.CriteriaCode = criterion.CriteriaCode;
        existing.CriteriaName = criterion.CriteriaName;
        existing.Description = criterion.Description;
        existing.CriteriaType = criterion.CriteriaType;
        existing.Unit = criterion.Unit;
        existing.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
    }

    public async Task<bool> ToggleStatusAsync(int id)
    {
        var criterion = await _context.Criteria
            .FirstOrDefaultAsync(x => x.CriteriaId == id);

        if (criterion == null)
        {
            return false;
        }

        if (string.Equals(criterion.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
        {
            var inEvaluatingBatch = await _context.EvaluationBatches
                .AsNoTracking()
                .AnyAsync(b => b.Status == BatchStatus.Evaluating && b.Criteria.Any(c => c.CriteriaId == id));

            if (inEvaluatingBatch)
            {
                throw new InvalidOperationException(
                    "Cannot deactivate a criterion while it is used in an Evaluating batch.");
            }
        }

        criterion.Status = string.Equals(
                criterion.Status,
                EntityStatus.Active,
                StringComparison.OrdinalIgnoreCase)
            ? EntityStatus.Inactive
            : EntityStatus.Active;

        criterion.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
        return true;
    }

    private static void Normalize(Criterion criterion)
    {
        criterion.CriteriaCode = criterion.CriteriaCode?.Trim() ?? string.Empty;
        criterion.CriteriaName = criterion.CriteriaName?.Trim() ?? string.Empty;
        criterion.Description = criterion.Description?.Trim();
        criterion.CriteriaType = criterion.CriteriaType?.Trim() ?? string.Empty;
        criterion.Unit = criterion.Unit?.Trim();
    }

    private static void Validate(Criterion criterion)
    {
        if (string.IsNullOrWhiteSpace(criterion.CriteriaCode))
        {
            throw new ArgumentException("Criteria code cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(criterion.CriteriaName))
        {
            throw new ArgumentException("Criteria name cannot be empty.");
        }

        if (!string.Equals(criterion.CriteriaType, CriteriaType.Benefit, StringComparison.Ordinal) &&
            !string.Equals(criterion.CriteriaType, CriteriaType.Cost, StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid criteria type. Only Benefit or Cost is allowed.");
        }
    }

    private async Task<bool> IsUsedInEvaluationOrDecisionAsync(int criteriaId)
    {
        return await _context.EvaluationScores
                   .AsNoTracking()
                   .AnyAsync(x => x.CriteriaId == criteriaId)
               || await _context.AhppairwiseComparisons
                   .AsNoTracking()
                   .AnyAsync(x => x.CriteriaRowId == criteriaId || x.CriteriaColId == criteriaId)
               || await _context.AhpevaluatorComparisons
                   .AsNoTracking()
                   .AnyAsync(x => x.CriteriaRowId == criteriaId || x.CriteriaColId == criteriaId)
               || await _context.AhpcriteriaWeights
                   .AsNoTracking()
                   .AnyAsync(x => x.CriteriaId == criteriaId)
               || await _context.TopsisIdealSolutions
                   .AsNoTracking()
                   .AnyAsync(x => x.CriteriaId == criteriaId)
               || await _context.EvaluationBatches
                   .AsNoTracking()
                   .AnyAsync(x => x.Criteria.Any(c => c.CriteriaId == criteriaId));
    }
}
