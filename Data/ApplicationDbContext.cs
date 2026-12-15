using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Data.Entities;

namespace SupplierSelectionDSS.Data;

public partial class ApplicationDbContext : DbContext
{
    public ApplicationDbContext()
    {
    }

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<AhpcriteriaWeight> AhpcriteriaWeights { get; set; }

    public virtual DbSet<AhppairwiseComparison> AhppairwiseComparisons { get; set; }

    public virtual DbSet<AhpevaluatorAssignment> AhpevaluatorAssignments { get; set; }

    public virtual DbSet<AhpevaluatorComparison> AhpevaluatorComparisons { get; set; }

    public virtual DbSet<Ahpresult> Ahpresults { get; set; }

    public virtual DbSet<Approval> Approvals { get; set; }

    public virtual DbSet<AuditLog> AuditLogs { get; set; }

    public virtual DbSet<BatchRoundSnapshot> BatchRoundSnapshots { get; set; }

    public virtual DbSet<Criterion> Criteria { get; set; }

    public virtual DbSet<EvaluationBatch> EvaluationBatches { get; set; }

    public virtual DbSet<EvaluationScore> EvaluationScores { get; set; }

    public virtual DbSet<ContractAwardDelivery> ContractAwardDeliveries { get; set; }

    public virtual DbSet<PostContractReview> PostContractReviews { get; set; }

    public virtual DbSet<WebhookOutboxMessage> WebhookOutboxMessages { get; set; }

    public virtual DbSet<IntegrationApiClient> IntegrationApiClients { get; set; }

    public virtual DbSet<AuthLoginAttempt> AuthLoginAttempts { get; set; }

    public virtual DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

    public virtual DbSet<ProductGroup> ProductGroups { get; set; }

    public virtual DbSet<Report> Reports { get; set; }

    public virtual DbSet<Supplier> Suppliers { get; set; }

    public virtual DbSet<TopsisIdealSolution> TopsisIdealSolutions { get; set; }

    public virtual DbSet<TopsisResult> TopsisResults { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<VwBatchCriteriaWeight> VwBatchCriteriaWeights { get; set; }

    public virtual DbSet<VwBatchRanking> VwBatchRankings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.UseCollation("Vietnamese_CI_AS");

        modelBuilder.Entity<AhpcriteriaWeight>(entity =>
        {
            entity.ToTable("AHPCriteriaWeights", tb => tb.HasTrigger("TR_AHPCriteriaWeights_ValidateCriteria"));

            entity.HasOne(d => d.Batch).WithMany(p => p.AhpcriteriaWeights)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPWeight_Batch");

            entity.HasOne(d => d.Criteria).WithMany(p => p.AhpcriteriaWeights)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPWeight_Criteria");
        });

        modelBuilder.Entity<AhppairwiseComparison>(entity =>
        {
            entity.ToTable("AHPPairwiseComparisons", tb => tb.HasTrigger("TR_AHPPairwiseComparisons_ValidateCriteria"));

            entity.Property(e => e.EvaluatedAt).HasDefaultValueSql("(sysdatetime())", "DF_AHPComp_EvaluatedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.AhppairwiseComparisons)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPComp_Batch");

            entity.HasOne(d => d.CriteriaCol).WithMany(p => p.AhppairwiseComparisonCriteriaCols)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPComp_CritCol");

            entity.HasOne(d => d.CriteriaRow).WithMany(p => p.AhppairwiseComparisonCriteriaRows)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPComp_CritRow");

            entity.HasOne(d => d.EvaluatedByNavigation).WithMany(p => p.AhppairwiseComparisons)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPComp_User");
        });

        modelBuilder.Entity<AhpevaluatorAssignment>(entity =>
        {
            entity.ToTable("AHPEvaluatorAssignments", tb => tb.HasTrigger("TR_AHPEvaluatorAssignments_ValidateBatchState"));

            entity.Property(e => e.ExpertWeight).HasDefaultValue(1.0000m, "DF_AHPEvalAssign_Weight");
            entity.Property(e => e.Status).HasDefaultValue("Assigned", "DF_AHPEvalAssign_Status");
            entity.Property(e => e.AssignedAt).HasDefaultValueSql("(sysdatetime())", "DF_AHPEvalAssign_AssignedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.AhpevaluatorAssignments)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvaluator_Batch");

            entity.HasOne(d => d.User).WithMany(p => p.AhpevaluatorAssignments)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvaluator_User");
        });

        modelBuilder.Entity<AhpevaluatorComparison>(entity =>
        {
            entity.ToTable("AHPEvaluatorComparisons", tb => tb.HasTrigger("TR_AHPEvaluatorComparisons_ValidateCriteria"));

            entity.Property(e => e.EvaluatedAt).HasDefaultValueSql("(sysdatetime())", "DF_AHPEvalComp_EvaluatedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.AhpevaluatorComparisons)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvalComp_Batch");

            entity.HasOne(d => d.User).WithMany(p => p.AhpevaluatorComparisons)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvalComp_User");

            entity.HasOne(d => d.CriteriaCol).WithMany(p => p.AhpevaluatorComparisonCriteriaCols)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvalComp_CritCol");

            entity.HasOne(d => d.CriteriaRow).WithMany(p => p.AhpevaluatorComparisonCriteriaRows)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPEvalComp_CritRow");
        });

        modelBuilder.Entity<Ahpresult>(entity =>
        {
            entity.ToTable("AHPResults", tb => tb.HasTrigger("TR_AHPResults_ValidateBatchState"));

            entity.Property(e => e.CalculatedAt).HasDefaultValueSql("(sysdatetime())", "DF_AHPResults_CalculatedAt");

            entity.HasOne(d => d.Batch).WithOne(p => p.Ahpresult)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_AHPResults_Batch");
        });

        modelBuilder.Entity<Approval>(entity =>
        {
            entity.ToTable(tb => tb.HasTrigger("TR_Approvals_ValidateSupplier"));

            entity.Property(e => e.ApprovalDate).HasDefaultValueSql("(sysdatetime())", "DF_Approval_Date");

            entity.HasOne(d => d.ApprovedByNavigation).WithMany(p => p.Approvals)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Approval_User");

            entity.HasOne(d => d.Batch).WithMany(p => p.Approvals)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Approval_Batch");

            entity.HasOne(d => d.SelectedSupplier).WithMany(p => p.Approvals).HasConstraintName("FK_Approval_Supplier");
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.Property(e => e.ActionTime).HasDefaultValueSql("(sysdatetime())", "DF_AuditLog_ActionTime");

            entity.HasOne(d => d.User).WithMany(p => p.AuditLogs).HasConstraintName("FK_AuditLog_User");
        });

        modelBuilder.Entity<Criterion>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Criteria_CreatedAt");
            entity.Property(e => e.Status).HasDefaultValue("Active", "DF_Criteria_Status");
        });

        modelBuilder.Entity<EvaluationBatch>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Batch_CreatedAt");
            entity.Property(e => e.Status).HasDefaultValue("Draft", "DF_Batch_Status");
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasOne(d => d.CreatedByNavigation).WithMany(p => p.EvaluationBatches)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Batch_User");

            entity.HasOne(d => d.Group).WithMany(p => p.EvaluationBatches)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Batch_Group");

            entity.HasMany(d => d.Criteria).WithMany(p => p.Batches)
                .UsingEntity<Dictionary<string, object>>(
                    "BatchCriterion",
                    r => r.HasOne<Criterion>().WithMany()
                        .HasForeignKey("CriteriaId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_BatchCriteria_Criteria"),
                    l => l.HasOne<EvaluationBatch>().WithMany()
                        .HasForeignKey("BatchId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_BatchCriteria_Batch"),
                    j =>
                    {
                        j.HasKey("BatchId", "CriteriaId");
                        j.ToTable("BatchCriteria");
                        j.IndexerProperty<int>("BatchId").HasColumnName("BatchID");
                        j.IndexerProperty<int>("CriteriaId").HasColumnName("CriteriaID");
                    });

            entity.HasMany(d => d.Suppliers).WithMany(p => p.Batches)
                .UsingEntity<Dictionary<string, object>>(
                    "BatchSupplier",
                    r => r.HasOne<Supplier>().WithMany()
                        .HasForeignKey("SupplierId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_BatchSuppliers_Supplier"),
                    l => l.HasOne<EvaluationBatch>().WithMany()
                        .HasForeignKey("BatchId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_BatchSuppliers_Batch"),
                    j =>
                    {
                        j.HasKey("BatchId", "SupplierId");
                        j.ToTable("BatchSuppliers");
                        j.IndexerProperty<int>("BatchId").HasColumnName("BatchID");
                        j.IndexerProperty<int>("SupplierId").HasColumnName("SupplierID");
                    });
        });

        modelBuilder.Entity<EvaluationScore>(entity =>
        {
            entity.ToTable(tb =>
            {
                tb.HasTrigger("TR_EvaluationScores_ValidateCriteria");
                tb.HasTrigger("TR_EvaluationScores_ValidateSupplier");
            });

            entity.Property(e => e.EvaluatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Score_EvaluatedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.EvaluationScores)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Score_Batch");

            entity.HasOne(d => d.Criteria).WithMany(p => p.EvaluationScores)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Score_Criteria");

            entity.HasOne(d => d.EvaluatedByNavigation).WithMany(p => p.EvaluationScores)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Score_User");

            entity.HasOne(d => d.Supplier).WithMany(p => p.EvaluationScores)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Score_Supplier");
        });

        modelBuilder.Entity<ProductGroup>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_ProductGroups_CreatedAt");
            entity.Property(e => e.Status).HasDefaultValue("Active", "DF_ProductGroups_Status");
        });

        modelBuilder.Entity<Report>(entity =>
        {
            entity.Property(e => e.GeneratedAt).HasDefaultValueSql("(sysdatetime())", "DF_Report_GeneratedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.Reports)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Report_Batch");

            entity.HasOne(d => d.GeneratedByNavigation).WithMany(p => p.Reports)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Report_User");
        });

        modelBuilder.Entity<Supplier>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Suppliers_CreatedAt");
            entity.Property(e => e.Status).HasDefaultValue("Active", "DF_Suppliers_Status");

            entity.HasMany(d => d.Groups).WithMany(p => p.Suppliers)
                .UsingEntity<Dictionary<string, object>>(
                    "SupplierGroup",
                    r => r.HasOne<ProductGroup>().WithMany()
                        .HasForeignKey("GroupId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_SupplierGroups_Group"),
                    l => l.HasOne<Supplier>().WithMany()
                        .HasForeignKey("SupplierId")
                        .OnDelete(DeleteBehavior.NoAction)
                        .HasConstraintName("FK_SupplierGroups_Supplier"),
                    j =>
                    {
                        j.HasKey("SupplierId", "GroupId");
                        j.ToTable("SupplierGroups");
                        j.IndexerProperty<int>("SupplierId").HasColumnName("SupplierID");
                        j.IndexerProperty<int>("GroupId").HasColumnName("GroupID");
                    });
        });

        modelBuilder.Entity<TopsisIdealSolution>(entity =>
        {
            entity.ToTable(tb => tb.HasTrigger("TR_TopsisIdealSolutions_ValidateCriteria"));

            entity.HasOne(d => d.Batch).WithMany(p => p.TopsisIdealSolutions)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Ideal_Batch");

            entity.HasOne(d => d.Criteria).WithMany(p => p.TopsisIdealSolutions)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Ideal_Criteria");
        });

        modelBuilder.Entity<TopsisResult>(entity =>
        {
            entity.ToTable(tb => tb.HasTrigger("TR_TopsisResults_ValidateSupplier"));

            entity.Property(e => e.CalculatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Topsis_CalculatedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.TopsisResults)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Topsis_Batch");

            entity.HasOne(d => d.Supplier).WithMany(p => p.TopsisResults)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Topsis_Supplier");
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_Users_CreatedAt");
            entity.Property(e => e.Status).HasDefaultValue("Active", "DF_Users_Status");
        });

        modelBuilder.Entity<VwBatchCriteriaWeight>(entity =>
        {
            entity.ToView("vw_BatchCriteriaWeights");
        });

        modelBuilder.Entity<VwBatchRanking>(entity =>
        {
            entity.ToView("vw_BatchRanking");
        });

        modelBuilder.Entity<BatchRoundSnapshot>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysdatetime())", "DF_BatchRoundSnapshots_CreatedAt");

            entity.HasOne(d => d.Batch).WithMany(p => p.BatchRoundSnapshots)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_BatchRoundSnapshots_Batch");

            entity.HasOne(d => d.Approval).WithMany(p => p.BatchRoundSnapshots)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_BatchRoundSnapshots_Approval");

            entity.HasOne(d => d.CreatedByNavigation).WithMany()
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_BatchRoundSnapshots_User");
        });

        modelBuilder.Entity<ContractAwardDelivery>(entity =>
        {
            entity.ToTable("ContractAwardDeliveries", tb => tb.HasTrigger("TR_ContractAwardDeliveries_ValidateCompletedBatch"));

            entity.Property(e => e.ConfirmedAt).HasDefaultValueSql("(sysdatetime())", "DF_ContractDeliveries_ConfirmedAt");
            entity.Property(e => e.Status).HasDefaultValue("Confirmed", "DF_ContractDeliveries_Status");

            entity.HasOne(d => d.Batch).WithMany(p => p.ContractAwardDeliveries)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_ContractDeliveries_Batch");

            entity.HasOne(d => d.Approval).WithMany(p => p.ContractAwardDeliveries)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_ContractDeliveries_Approval");

            entity.HasOne(d => d.Supplier).WithMany(p => p.ContractAwardDeliveries)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_ContractDeliveries_Supplier");

            entity.HasOne(d => d.ConfirmedByNavigation).WithMany(p => p.ContractAwardDeliveries)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_ContractDeliveries_User");
        });

        modelBuilder.Entity<PostContractReview>(entity =>
        {
            entity.ToTable(tb => tb.HasTrigger("TR_PostContractReviews_ValidateCompletedBatch"));

            entity.Property(e => e.ReviewedAt).HasDefaultValueSql("(sysdatetime())", "DF_PostContract_ReviewedAt");
            entity.Property(e => e.IsVerified).HasDefaultValue(false, "DF_PostContract_IsVerified");

            entity.HasOne(d => d.Batch).WithMany(p => p.PostContractReviews)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_PostContractReviews_Batch");

            entity.HasOne(d => d.Supplier).WithMany(p => p.PostContractReviews)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_PostContractReviews_Supplier");

            entity.HasOne(d => d.Delivery).WithMany(p => p.PostContractReviews)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_PostContractReviews_Delivery");

            entity.HasOne(d => d.ReviewedByNavigation).WithMany(p => p.PostContractReviews)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_PostContractReviews_User");
        });

        modelBuilder.Entity<WebhookOutboxMessage>(entity =>
        {
            entity.Property(e => e.Status).HasDefaultValue("Pending", "DF_WebhookOutbox_Status");
            entity.Property(e => e.AttemptCount).HasDefaultValue(0, "DF_WebhookOutbox_Attempts");
            entity.Property(e => e.MaxAttempts).HasDefaultValue(5, "DF_WebhookOutbox_MaxAttempts");
            entity.Property(e => e.NextAttemptAtUtc).HasDefaultValueSql("(sysutcdatetime())", "DF_WebhookOutbox_NextAttempt");
            entity.Property(e => e.CreatedAtUtc).HasDefaultValueSql("(sysutcdatetime())", "DF_WebhookOutbox_CreatedAt");
        });

        modelBuilder.Entity<IntegrationApiClient>(entity =>
        {
            entity.Property(e => e.Status).HasDefaultValue("Active", "DF_IntegrationApiClients_Status");
            entity.Property(e => e.CreatedAtUtc).HasDefaultValueSql("(sysutcdatetime())", "DF_IntegrationApiClients_CreatedAt");
        });

        modelBuilder.Entity<AuthLoginAttempt>(entity =>
        {
            entity.Property(e => e.FailedCount).HasDefaultValue(0, "DF_AuthLoginAttempts_Count");
            entity.Property(e => e.UpdatedAtUtc).HasDefaultValueSql("(sysutcdatetime())", "DF_AuthLoginAttempts_UpdatedAt");
        });

        modelBuilder.Entity<DataProtectionKey>(entity =>
        {
            entity.Property(e => e.CreatedAtUtc).HasDefaultValueSql("(sysutcdatetime())", "DF_DataProtectionKeys_CreatedAt");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}