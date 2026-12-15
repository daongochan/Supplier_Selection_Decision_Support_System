#!/usr/bin/env python3
"""
tools/verify/test_upgrade_patch.py

Automated F08 end-to-end verification of the idempotent upgrade patch:
  database/patches/20261216_phase5_integrity_and_enterprise_readiness.sql

Scenarios verified on an isolated SQL Server instance:
  1. Provision genuine v1.9.0 schema & seed (from git commit e9e593e57b69826f1237227861bf0386e15ea565)
     and assert baseline object counts (21 tables, 2 views, 9 triggers, 24 IX_ indexes).
  2. Populate realistic v1.9.0 transactional records (completed batch, scores, AHP,
     TOPSIS, approval, snapshot, report, and a legacy PostContractReviews row).
  3. Safety guards reject wrong target databases (non-DSS DB, master, mismatched ExpectedDatabase)
     prior to any DDL execution.
  4. Apply upgrade patch TWICE cleanly (idempotent) and verify unified schema counts
     (26 tables, 2 views, 12 triggers, 27 IX_ indexes) + IsVerified = 0 on legacy KPI rows.
  5. Execute BACKUP DATABASE WITH CHECKSUM -> RESTORE VERIFYONLY -> RESTORE DATABASE
     to a separate test DB -> DBCC CHECKDB -> verify exact pre/post-restore row parity.
"""

import os
import re
import shutil
import subprocess
import sys
import tempfile
import uuid

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
PATCH_SQL = os.path.join(REPO_ROOT, "database", "patches", "20261216_phase5_integrity_and_enterprise_readiness.sql")
BASELINE_COMMIT = "e9e593e57b69826f1237227861bf0386e15ea565"
SERVER = os.environ.get("DSS_TEST_SQL_SERVER", r"np:\\.\pipe\sql\query" if os.name == "nt" else "localhost")


def run_sqlcmd(args: list[str], db_name: str = "master", check: bool = True) -> tuple[int, str]:
    sql_user = os.environ.get("DSS_TEST_SQL_USER")
    sql_pass = os.environ.get("DSS_TEST_SQL_PASSWORD")
    auth_args = ["-U", sql_user, "-P", sql_pass] if sql_user and sql_pass else ["-E"]
    cmd = ["sqlcmd", "-S", SERVER] + auth_args + ["-C", "-b", "-l", "20", "-d", db_name] + args
    proc = subprocess.run(cmd, cwd=REPO_ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace")
    combined = (proc.stdout or "") + ("\n" + proc.stderr if proc.stderr else "")
    if check and proc.returncode != 0:
        raise RuntimeError(f"sqlcmd failed (exit {proc.returncode}) on [{db_name}]:\n{combined}")
    return proc.returncode, combined


def run_sql_text(db_name: str, sql_text: str, check: bool = True, extra_args: list[str] | None = None) -> tuple[int, str]:
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".sql", delete=False) as tf:
        tf.write(sql_text)
        tf_path = tf.name
    try:
        args = (extra_args or []) + ["-i", tf_path]
        return run_sqlcmd(args, db_name=db_name, check=check)
    finally:
        if os.path.exists(tf_path):
            os.remove(tf_path)


def git_show_text(spec: str) -> str:
    proc = subprocess.run(["git", "show", spec], cwd=REPO_ROOT, capture_output=True, text=True, encoding="utf-8")
    if proc.returncode != 0:
        raise RuntimeError(f"git show {spec} failed:\n{proc.stderr}")
    return proc.stdout


def query_single_row(db_name: str, sql: str) -> list[str]:
    _, out = run_sqlcmd(["-h", "-1", "-W", "-s", "|", "-Q", f"SET NOCOUNT ON; {sql}"], db_name=db_name)
    lines = [
        ln.strip()
        for ln in out.splitlines()
        if ln.strip()
        and not ln.strip().startswith("(")
        and not ln.strip().lower().startswith("changed database context")
        and not ln.strip().lower().startswith("sqlcmd:")
    ]
    if not lines:
        raise RuntimeError(f"No rows returned from [{db_name}] for query:\n{sql}\nOutput:\n{out}")
    return [col.strip() for col in lines[0].split("|")]


def get_object_counts(db_name: str) -> tuple[int, int, int, int]:
    cols = query_single_row(
        db_name,
        """
        SELECT
            (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0),
            (SELECT COUNT(*) FROM sys.views WHERE is_ms_shipped = 0),
            (SELECT COUNT(*) FROM sys.triggers WHERE parent_class = 1 AND is_ms_shipped = 0),
            (SELECT COUNT(*) FROM sys.indexes i INNER JOIN sys.tables t ON i.object_id = t.object_id WHERE t.is_ms_shipped = 0 AND i.is_primary_key = 0 AND i.is_unique_constraint = 0 AND i.name LIKE N'IX_%');
        """,
    )
    return tuple(int(x) for x in cols[:4])


def drop_db(db_name: str) -> None:
    sql = f"""
    IF DB_ID(N'{db_name}') IS NOT NULL
    BEGIN
        ALTER DATABASE [{db_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
        DROP DATABASE [{db_name}];
    END
    """
    run_sqlcmd(["-Q", sql], db_name="master", check=False)


def main() -> int:
    uid = uuid.uuid4().hex[:8].upper()
    wrong_db = f"DSS_WrongTarget_{uid}"
    upgrade_db = f"DSS_UpgradeTest_{uid}"
    restore_db = f"DSS_RestoreTest_{uid}"
    tmp_dir = tempfile.mkdtemp(prefix="dss_f08_upgrade_")
    sql_temp_dir = os.environ.get("DSS_SQL_SERVER_TEMP_DIR", tmp_dir)
    bak_path = ""

    print("=" * 72)
    print(f"F08 UPGRADE & DR VERIFICATION on SQL Server: {SERVER}")
    print(f"Baseline commit: {BASELINE_COMMIT}")
    print("=" * 72)

    try:
        # 1. Fetch v1.9.0 schema & seed cleanly from Git baseline
        print("[1/5] Provisioning genuine v1.9.0 schema & seed from baseline commit...")
        v190_schema = git_show_text(f"{BASELINE_COMMIT}:database/01_schema.sql")
        v190_seed = git_show_text(f"{BASELINE_COMMIT}:database/02_seed.sql")

        schema_sql_path = os.path.join(tmp_dir, "v190_schema.sql")
        seed_sql_path = os.path.join(tmp_dir, "v190_seed.sql")
        with open(schema_sql_path, "w", encoding="utf-8") as f:
            f.write(re.sub(r"\bSupplierSelectionDSS\b", upgrade_db, v190_schema))
        with open(seed_sql_path, "w", encoding="utf-8") as f:
            f.write(re.sub(r"\bSupplierSelectionDSS\b", upgrade_db, v190_seed))

        run_sqlcmd(["-v", "ConfirmRecreate=YES", "-i", schema_sql_path], db_name="master")
        run_sqlcmd(["-i", seed_sql_path], db_name=upgrade_db)

        t, v, tr, ix = get_object_counts(upgrade_db)
        assert (t, v, tr, ix) == (21, 2, 9, 24), f"Expected v1.9.0 (21, 2, 9, 24), got {(t, v, tr, ix)}"
        print(f"  Verified v1.9.0 baseline counts: Tables={t}, Views={v}, Triggers={tr}, IX={ix}")

        # 2. Populate realistic v1.9.0 transactional records (including legacy PostContractReviews)
        print("[2/5] Seeding populated v1.9.0 transactional decision & legacy KPI records...")
        populate_sql = """
        SET NOCOUNT ON;
        DECLARE @AdminId INT = (SELECT TOP 1 UserID FROM Users ORDER BY UserID);
        DECLARE @GroupId INT = (SELECT TOP 1 GroupID FROM ProductGroups ORDER BY GroupID);
        DECLARE @Sup1 INT = (SELECT TOP 1 SupplierID FROM Suppliers ORDER BY SupplierID);
        DECLARE @Sup2 INT = (SELECT SupplierID FROM Suppliers ORDER BY SupplierID OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY);
        DECLARE @Crit1 INT = (SELECT TOP 1 CriteriaID FROM Criteria ORDER BY CriteriaID);
        DECLARE @Crit2 INT = (SELECT CriteriaID FROM Criteria ORDER BY CriteriaID OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY);

        INSERT INTO EvaluationBatches (BatchCode, BatchName, GroupID, Status, CreatedBy)
        VALUES (N'UPG-B01', N'v1.9.0 Upgrade Continuity Batch', @GroupId, N'Evaluating', @AdminId);
        DECLARE @BatchId INT = SCOPE_IDENTITY();

        INSERT INTO BatchSuppliers (BatchID, SupplierID) VALUES (@BatchId, @Sup1), (@BatchId, @Sup2);
        INSERT INTO BatchCriteria (BatchID, CriteriaID) VALUES (@BatchId, @Crit1), (@BatchId, @Crit2);

        INSERT INTO EvaluationScores (BatchID, SupplierID, CriteriaID, ScoreValue, EvaluatedBy)
        VALUES (@BatchId, @Sup1, @Crit1, 100, @AdminId),
               (@BatchId, @Sup1, @Crit2, 9, @AdminId),
               (@BatchId, @Sup2, @Crit1, 120, @AdminId),
               (@BatchId, @Sup2, @Crit2, 8, @AdminId);

        INSERT INTO AHPPairwiseComparisons (BatchID, CriteriaRowID, CriteriaColID, ComparisonValue, EvaluatedBy)
        VALUES (@BatchId, @Crit1, @Crit2, 2.0, @AdminId);

        INSERT INTO AHPResults (BatchID, LambdaMax, CIValue, RIValue, CRValue, IsConsistent, n)
        VALUES (@BatchId, 2.0, 0.0, 0.0, 0.0, 1, 2);

        INSERT INTO AHPCriteriaWeights (BatchID, CriteriaID, WeightValue)
        VALUES (@BatchId, @Crit1, 0.666667), (@BatchId, @Crit2, 0.333333);

        INSERT INTO TopsisIdealSolutions (BatchID, CriteriaID, PISValue, NISValue)
        VALUES (@BatchId, @Crit1, 0.30, 0.45), (@BatchId, @Crit2, 0.25, 0.15);

        INSERT INTO TopsisResults (BatchID, SupplierID, DistanceToPIS, DistanceToNIS, ClosenessCoefficient, RankNo)
        VALUES (@BatchId, @Sup1, 0.05, 0.25, 0.833333, 1),
               (@BatchId, @Sup2, 0.25, 0.05, 0.166667, 2);

        INSERT INTO Approvals (BatchID, SelectedSupplierID, ApprovedBy, ApprovalDate, Notes, Status, IsFinal)
        VALUES (@BatchId, @Sup1, @AdminId, SYSDATETIME(), N'Approved prior to Phase 5 upgrade', N'Approved', 1);
        DECLARE @AppId INT = SCOPE_IDENTITY();

        INSERT INTO BatchRoundSnapshots (BatchID, SnapshotType, SnapshotData, CreatedBy)
        VALUES (@BatchId, N'FinalApproval', N'{"SchemaVersion":1,"BatchCode":"UPG-B01","SelectedSupplierCode":"SUP001","Notes":"v1.9.0 historical record"}', @AdminId);

        UPDATE EvaluationBatches SET Status = N'Completed', CompletedAt = SYSDATETIME() WHERE BatchID = @BatchId;

        INSERT INTO Reports (BatchID, ReportType, GeneratedBy, FilePath)
        VALUES (@BatchId, N'PDF', @AdminId, N'App_Data/reports/UPG-B01_legacy.pdf');

        INSERT INTO PostContractReviews (BatchID, SupplierID, ReviewedBy, OnTimeDeliveryRate, QualityAcceptanceRate, PriceComplianceRate, ServiceResponsivenessScore, OverallKpiScore, ReviewNotes)
        VALUES (@BatchId, @Sup1, @AdminId, 92.50, 95.00, 88.00, 9.00, 91.58, N'Legacy v1.9.0 review without DeliveryID');
        """
        run_sql_text(upgrade_db, populate_sql)

        pre_state = query_single_row(
            upgrade_db,
            """
            SELECT
                (SELECT COUNT(*) FROM Users),
                (SELECT COUNT(*) FROM Suppliers),
                (SELECT COUNT(*) FROM EvaluationBatches WHERE BatchCode = N'UPG-B01' AND Status = N'Completed'),
                (SELECT COUNT(*) FROM Approvals WHERE IsFinal = 1),
                (SELECT COUNT(*) FROM Reports WHERE FilePath = N'App_Data/reports/UPG-B01_legacy.pdf'),
                (SELECT CAST(OverallKpiScore AS NVARCHAR(20)) FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01')),
                (SELECT LEN(SnapshotData) FROM BatchRoundSnapshots WHERE SnapshotType = N'FinalApproval');
            """,
        )
        print(f"  Pre-upgrade parity fingerprint: {pre_state}")

        # 3. Verify wrong-target DB safety guards reject BEFORE executing any DDL
        print("[3/5] Verifying wrong-target DB safety guards reject mismatched / non-DSS targets...")
        run_sqlcmd(["-Q", f"CREATE DATABASE [{wrong_db}];"], db_name="master")
        run_sqlcmd(["-Q", "CREATE TABLE dbo.UnrelatedNonDssTable (Id INT PRIMARY KEY);"], db_name=wrong_db)

        rc_wrong, out_wrong = run_sqlcmd(["-v", f"ExpectedDatabase={wrong_db}", "-i", PATCH_SQL], db_name=wrong_db, check=False)
        assert rc_wrong != 0, f"Expected wrong target DB to be rejected, got rc={rc_wrong}\n{out_wrong}"
        wt, _, _, _ = get_object_counts(wrong_db)
        assert wt == 1, f"Wrong DB should still have only 1 unrelated table, found {wt}"

        rc_master, out_master = run_sqlcmd(["-i", PATCH_SQL], db_name="master", check=False)
        assert rc_master != 0, f"Expected master DB to be rejected, got rc={rc_master}\n{out_master}"

        rc_mismatch, out_mismatch = run_sqlcmd(["-v", "ExpectedDatabase=WrongName", "-i", PATCH_SQL], db_name=upgrade_db, check=False)
        assert rc_mismatch != 0, f"Expected mismatched ExpectedDatabase to fail, got rc={rc_mismatch}\n{out_mismatch}"
        print("  Safety guards verified: rejected non-DSS DB, master, and mismatched ExpectedDatabase.")

        # 4. Apply upgrade patch TWICE cleanly (idempotency check)
        print("[4/5] Applying 20261216 upgrade patch TWICE (idempotency & legacy data check)...")
        run_sqlcmd(["-v", f"ExpectedDatabase={upgrade_db}", "-i", PATCH_SQL], db_name=upgrade_db)
        run_sqlcmd(["-v", f"ExpectedDatabase={upgrade_db}", "-i", PATCH_SQL], db_name=upgrade_db)

        ut, uv, utr, uix = get_object_counts(upgrade_db)
        assert (ut, uv, utr, uix) == (26, 2, 12, 27), f"Expected upgraded (26, 2, 12, 27), got {(ut, uv, utr, uix)}"

        post_state = query_single_row(
            upgrade_db,
            """
            SELECT
                (SELECT COUNT(*) FROM Users),
                (SELECT COUNT(*) FROM Suppliers),
                (SELECT COUNT(*) FROM EvaluationBatches WHERE BatchCode = N'UPG-B01' AND Status = N'Completed'),
                (SELECT COUNT(*) FROM Approvals WHERE IsFinal = 1),
                (SELECT COUNT(*) FROM Reports WHERE FilePath = N'App_Data/reports/UPG-B01_legacy.pdf'),
                (SELECT CAST(OverallKpiScore AS NVARCHAR(20)) FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01')),
                (SELECT LEN(SnapshotData) FROM BatchRoundSnapshots WHERE SnapshotType = N'FinalApproval'),
                (SELECT CAST(IsVerified AS INT) FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01')),
                (SELECT CASE WHEN DeliveryID IS NULL THEN 1 ELSE 0 END FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01'));
            """,
        )
        assert post_state[:7] == pre_state, f"Data mismatch after upgrade! Pre={pre_state}, Post={post_state[:7]}"
        assert post_state[7] == "0" and post_state[8] == "1", f"Legacy KPI must remain IsVerified=0 and DeliveryID IS NULL, got {post_state[7:]}"
        print(f"  Idempotent double-apply PASSED: schema=({ut}, {uv}, {utr}, {uix}), pre/post parity intact, legacy IsVerified=0.")

        # 5. Backup -> VERIFYONLY -> Restore to fresh DB -> DBCC CHECKDB -> Row Parity
        print("[5/5] Running BACKUP WITH CHECKSUM -> RESTORE VERIFYONLY -> RESTORE DATABASE -> DBCC CHECKDB...")
        bak_path = os.path.join(sql_temp_dir, f"{upgrade_db}.bak")
        run_sqlcmd(["-Q", f"BACKUP DATABASE [{upgrade_db}] TO DISK = N'{bak_path}' WITH CHECKSUM, INIT;"], db_name="master")
        run_sqlcmd(["-Q", f"RESTORE VERIFYONLY FROM DISK = N'{bak_path}' WITH CHECKSUM;"], db_name="master")

        _, filelist_out = run_sqlcmd(
            ["-h", "-1", "-W", "-s", "|", "-Q", f"SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'{bak_path}';"],
            db_name="master",
        )
        move_clauses = []
        for idx, line in enumerate(filelist_out.splitlines()):
            parts = [p.strip() for p in line.split("|")]
            if len(parts) < 3 or not parts[0] or parts[0].startswith("("):
                continue
            logical_name = parts[0]
            file_type = parts[2].upper()
            ext = "ldf" if file_type == "L" else "mdf"
            dest_file = os.path.join(sql_temp_dir, f"{restore_db}_{idx}.{ext}")
            move_clauses.append(f"MOVE N'{logical_name}' TO N'{dest_file}'")

        assert len(move_clauses) >= 2, f"Unexpected RESTORE FILELISTONLY output:\n{filelist_out}"
        restore_sql = f"RESTORE DATABASE [{restore_db}] FROM DISK = N'{bak_path}' WITH {', '.join(move_clauses)}, REPLACE, CHECKSUM;"
        run_sqlcmd(["-Q", restore_sql], db_name="master")
        run_sqlcmd(["-Q", f"DBCC CHECKDB ([{restore_db}]) WITH NO_INFOMSGS, ALL_ERRORMSGS;"], db_name="master")

        rt, rv, rtr, rix = get_object_counts(restore_db)
        assert (rt, rv, rtr, rix) == (26, 2, 12, 27), f"Expected restored (26, 2, 12, 27), got {(rt, rv, rtr, rix)}"
        restored_state = query_single_row(
            restore_db,
            """
            SELECT
                (SELECT COUNT(*) FROM Users),
                (SELECT COUNT(*) FROM Suppliers),
                (SELECT COUNT(*) FROM EvaluationBatches WHERE BatchCode = N'UPG-B01' AND Status = N'Completed'),
                (SELECT COUNT(*) FROM Approvals WHERE IsFinal = 1),
                (SELECT COUNT(*) FROM Reports WHERE FilePath = N'App_Data/reports/UPG-B01_legacy.pdf'),
                (SELECT CAST(OverallKpiScore AS NVARCHAR(20)) FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01')),
                (SELECT LEN(SnapshotData) FROM BatchRoundSnapshots WHERE SnapshotType = N'FinalApproval'),
                (SELECT CAST(IsVerified AS INT) FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01')),
                (SELECT CASE WHEN DeliveryID IS NULL THEN 1 ELSE 0 END FROM PostContractReviews WHERE BatchID = (SELECT BatchID FROM EvaluationBatches WHERE BatchCode = N'UPG-B01'));
            """,
        )
        assert restored_state == post_state, f"Restored DB parity mismatch! Expected={post_state}, Actual={restored_state}"
        print(f"  Backup/Verify/Restore/CHECKDB/Parity PASSED cleanly on [{restore_db}].")
        print("[OK] F08 all 5 verification stages PASSED.")
        return 0
    finally:
        drop_db(wrong_db)
        drop_db(upgrade_db)
        drop_db(restore_db)
        if bak_path and os.path.exists(bak_path):
            try:
                os.remove(bak_path)
            except OSError:
                pass
        shutil.rmtree(tmp_dir, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
