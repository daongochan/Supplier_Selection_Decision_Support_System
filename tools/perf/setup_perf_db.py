#!/usr/bin/env python3
"""
tools/perf/setup_perf_db.py

Idempotent setup for the performance benchmark database (e.g. SupplierSelectionDSS_Perf).
1. Creates target DB from database/01_schema.sql (with ConfirmRecreate=YES).
2. Applies database/02_seed.sql base seed.
3. Generates realistic benchmark workload with all SQL triggers active:
   - 200 Suppliers across 10 Product Groups
   - 12 Criteria (Benefit/Cost, Point/Unit)
   - 40 Evaluation Batches (EB01..EB15 Completed after seeding Evaluating -> Approvals/Snapshots)
   - Complete AHP + TOPSIS results + Approvals + FinalApproval BatchRoundSnapshots + Reports
   - 30,000+ AuditLogs across 6 months

Safety:
  - Accepts ONLY target databases ending with _Perf, _Test, or containing Perf (e.g. SupplierSelectionDSS_Perf_Audit).
  - Honors DSS_PERF_CONNECTION_STRING and DSS_TEST_SQL_SERVER; refuses to touch production DB SupplierSelectionDSS.
"""

import argparse
import os
import re
import subprocess
import sys
import tempfile

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
SCHEMA_SQL = os.path.join(REPO_ROOT, "database", "01_schema.sql")
SEED_SQL = os.path.join(REPO_ROOT, "database", "02_seed.sql")
PERF_SEED_SQL = os.path.join(REPO_ROOT, "tools", "perf", "seed_perf_data.sql")


def parse_perf_connection_string(conn_str: str) -> tuple[str | None, str | None]:
    server = None
    db_name = None
    for part in conn_str.split(";"):
        if "=" not in part:
            continue
        k, v = part.split("=", 1)
        kl = k.strip().lower()
        val = v.strip()
        if kl in ("server", "data source", "addr", "address", "network address"):
            server = val
        elif kl in ("database", "initial catalog"):
            db_name = val
    return server, db_name


def run_sqlcmd(server: str, sql_file: str, db_name: str = "master", extra_vars: list | None = None) -> None:
    cmd = ["sqlcmd", "-S", server, "-E", "-C", "-b", "-d", db_name]
    if extra_vars:
        for v in extra_vars:
            cmd.extend(["-v", v])
    cmd.extend(["-i", sql_file])

    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        print(f"Error running sqlcmd for {sql_file}:\nSTDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}", file=sys.stderr)
        sys.exit(proc.returncode or 1)
    else:
        out = proc.stdout.strip()
        if out:
            print(out)


def create_perf_schema(server: str, db_name: str) -> None:
    print(f"[1/3] Preparing schema for {db_name} on {server}...")
    with open(SCHEMA_SQL, "r", encoding="utf-8") as f:
        content = f.read()

    perf_content = re.sub(r"\bSupplierSelectionDSS\b", db_name, content)

    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".sql", delete=False) as tmp:
        tmp.write(perf_content)
        tmp_path = tmp.name

    try:
        print(f"  Executing schema creation on SQL Server ({server}) ...")
        run_sqlcmd(server, tmp_path, db_name="master", extra_vars=["ConfirmRecreate=YES"])
    finally:
        if os.path.exists(tmp_path):
            os.remove(tmp_path)


def apply_base_seed(server: str, db_name: str) -> None:
    print(f"[2/3] Applying base seed to {db_name}...")
    with open(SEED_SQL, "r", encoding="utf-8") as f:
        content = f.read()

    perf_content = re.sub(r"\bSupplierSelectionDSS\b", db_name, content)
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".sql", delete=False) as tmp:
        tmp.write(perf_content)
        tmp_path = tmp.name

    try:
        run_sqlcmd(server, tmp_path, db_name=db_name)
    finally:
        if os.path.exists(tmp_path):
            os.remove(tmp_path)


def apply_perf_data(server: str, db_name: str) -> None:
    print("[3/3] Generating realistic benchmark data (200 suppliers, 40 batches, 30,000+ audit logs)...")
    run_sqlcmd(server, PERF_SEED_SQL, db_name=db_name)


def verify_perf_db(server: str, db_name: str) -> None:
    query = """
    SET NOCOUNT ON;
    SELECT 'Users' AS TableName, COUNT(*) AS [RowCount] FROM Users
    UNION ALL SELECT 'ProductGroups', COUNT(*) FROM ProductGroups
    UNION ALL SELECT 'Suppliers', COUNT(*) FROM Suppliers
    UNION ALL SELECT 'Criteria', COUNT(*) FROM Criteria
    UNION ALL SELECT 'EvaluationBatches', COUNT(*) FROM EvaluationBatches
    UNION ALL SELECT 'EvaluationScores', COUNT(*) FROM EvaluationScores
    UNION ALL SELECT 'AHPResults', COUNT(*) FROM AHPResults
    UNION ALL SELECT 'TopsisResults', COUNT(*) FROM TopsisResults
    UNION ALL SELECT 'Approvals', COUNT(*) FROM Approvals
    UNION ALL SELECT 'BatchRoundSnapshots', COUNT(*) FROM BatchRoundSnapshots
    UNION ALL SELECT 'Reports', COUNT(*) FROM Reports
    UNION ALL SELECT 'AuditLogs', COUNT(*) FROM AuditLogs;
    """
    cmd = ["sqlcmd", "-S", server, "-E", "-C", "-b", "-d", db_name, "-Q", query]
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        print(f"Error verifying {db_name}:\n{proc.stderr}", file=sys.stderr)
        sys.exit(proc.returncode or 1)
    print(proc.stdout)

    check_query = """
    SET NOCOUNT ON;
    SELECT
        (SELECT COUNT(*) FROM Suppliers) AS Suppliers,
        (SELECT COUNT(*) FROM EvaluationBatches) AS Batches,
        (SELECT COUNT(*) FROM AuditLogs) AS AuditLogs,
        (SELECT COUNT(*) FROM BatchRoundSnapshots WHERE SnapshotType = N'FinalApproval') AS Snapshots,
        (SELECT COUNT(*) FROM Reports) AS Reports;
    """
    check_cmd = ["sqlcmd", "-S", server, "-E", "-C", "-b", "-h", "-1", "-W", "-d", db_name, "-Q", check_query]
    cproc = subprocess.run(check_cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if cproc.returncode != 0:
        print(f"Error reading perf row counts:\n{cproc.stderr}", file=sys.stderr)
        sys.exit(cproc.returncode or 1)

    tokens = [line.strip() for line in cproc.stdout.splitlines() if line.strip() and not line.strip().startswith("(")]
    if not tokens:
        print("Failed to read perf count row.", file=sys.stderr)
        sys.exit(1)
    counts = [int(x) for x in tokens[0].split()]
    if len(counts) < 5:
        print(f"Unexpected count tokens: {tokens}", file=sys.stderr)
        sys.exit(1)

    suppliers, batches, audit_logs, snapshots, reports = counts[:5]
    if suppliers < 200 or batches < 40 or audit_logs < 30000 or snapshots < 15 or reports < 30:
        print(
            f"PERF SEED THRESHOLD FAILED: suppliers={suppliers}, batches={batches}, audit_logs={audit_logs}, snapshots={snapshots}, reports={reports}",
            file=sys.stderr,
        )
        sys.exit(1)


def main() -> int:
    parser = argparse.ArgumentParser(description="Setup Performance Benchmark Database for Supplier Selection DSS")
    parser.add_argument("--server", type=str, default=None, help="SQL Server instance (default: DSS_PERF_CONNECTION_STRING, DSS_TEST_SQL_SERVER env, or '.')")
    parser.add_argument("--db-name", type=str, default=None, help="Database name (default: from DSS_PERF_CONNECTION_STRING or SupplierSelectionDSS_Perf)")
    args = parser.parse_args()

    env_perf_conn = os.environ.get("DSS_PERF_CONNECTION_STRING") or ""
    conn_server, conn_db = parse_perf_connection_string(env_perf_conn) if env_perf_conn else (None, None)

    server = args.server or conn_server or os.environ.get("DSS_TEST_SQL_SERVER") or "."
    db_name = args.db_name or conn_db or "SupplierSelectionDSS_Perf"

    # Security check: Never target production / main dev database
    if db_name == "SupplierSelectionDSS" or not (db_name.endswith(("_Perf", "_Test")) or "Perf" in db_name):
        print(f"SECURITY ERROR: Target database name '{db_name}' is not allowed.", file=sys.stderr)
        print("Performance DB setup only allows targets containing Perf or ending with _Perf / _Test.", file=sys.stderr)
        return 1

    print("=" * 70)
    print(f"INITIALIZING PERFORMANCE BENCHMARK DATABASE: {db_name} on {server}")
    print("=" * 70)
    create_perf_schema(server, db_name)
    apply_base_seed(server, db_name)
    apply_perf_data(server, db_name)
    print("Benchmark Database Verification:")
    verify_perf_db(server, db_name)
    print(f"{db_name} is ready for performance testing.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
