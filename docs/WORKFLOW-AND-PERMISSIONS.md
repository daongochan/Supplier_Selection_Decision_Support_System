# Supplier Selection DSS — Workflow, Permissions & Concurrency Architecture

**Repository:** `https://github.com/daongochan/Supplier_Selection_Decision_Support_System`  
**Branch:** `fix/system-audit-20261023`  
**Date:** 2026-10-23

---

## 1. Evaluation Batch State Machine

Every `EvaluationBatch` progresses through a strict lifecycle enforced at three layers:
1. **Domain Rules:** `EvaluationBatchStateRules` & `BatchWorkflowReadinessService`
2. **Aggregate Concurrency Protocol:** `BatchConcurrencyHelper` (`EvaluationBatch.RowVersion`)
3. **Database Triggers:** SQL Server `AFTER INSERT, UPDATE, DELETE` triggers on scope and workflow child tables

```mermaid
stateDiagram-v2
    [*] --> Draft : Create Batch (>=2 Suppliers, >=2 Criteria)
    Draft --> Evaluating : Start Batch (PurchasingStaff / Administrator)
    Draft --> Cancelled : Cancel Batch (PurchasingStaff / Manager / Administrator)
    Evaluating --> Evaluating : Save Scores / Save & Calculate AHP / Calculate TOPSIS / Reject / Re-evaluate (New Round)
    Evaluating --> Completed : Final Approve (Manager / Administrator)
    Evaluating --> Cancelled : Cancel Batch (PurchasingStaff / Manager / Administrator)
    Completed --> [*] : Frozen Snapshot & Report Generation
    Cancelled --> [*] : Terminal Locked State
```

### 1.1. State Invariants

| Batch Status | Scope (`Suppliers`, `Criteria`) | Scores / AHP / TOPSIS / Approvals | Reports (`PDF`, `Excel`) |
|---|---|---|---|
| `Draft` | Created with $\ge 2$ Active suppliers in group and $\ge 2$ Active criteria | Locked (must transition to `Evaluating` first) | Locked |
| `Evaluating` | Locked | Mutable by authorized roles; guarded by `RowVersion` | Locked |
| `Completed` | Locked (SQL Trigger + Service) | Permanently locked; served from frozen `FinalApproval` snapshot | Enabled (`Manager`, `Administrator`) |
| `Cancelled` | Locked (SQL Trigger + Service) | Permanently locked | Locked |

---

## 2. Role-Based Access Control (RBAC) Matrix

| Module / Action | `Administrator` | `PurchasingStaff` | `Expert` | `Manager` |
|---|:---:|:---:|:---:|:---:|
| **Dashboard (`/Dashboard`)** | Read | Read | Read | Read |
| **Suppliers CRUD (`/Supplier/Index`, `Create`, `Edit`, `ToggleStatus`)** | Full CRUD | Full CRUD | — | — |
| **Supplier Scorecard (`/Supplier/Details/{id}`)** | Read | Read | Read | Read |
| **Product Groups (`/ProductGroup/*`)** | Full CRUD | Full CRUD | — | — |
| **Evaluation Criteria (`/Criteria/*`)** | Full CRUD | Full CRUD | — | — |
| **Batch List & Details (`/EvaluationBatch`)** | Read | Read | Read | Read |
| **Create / Edit Draft / Clone / Start Batch** | Execute | Execute | — | — |
| **Cancel Batch** | Execute | — | — | Execute |
| **Evaluation Scores, Excel Template & Import (`/Evaluation/*`)** | Read & Write | Read & Write | Read & Write | Read |
| **AHP Weights & Expert Matrix (`/AHP/*`, `Expert/Save`)** | Read & Write | — | Read & Write | — |
| **Group AHP Committee & AIJ Aggregation (`Committee/*`)** | Execute | — | — | — |
| **TOPSIS Calculation (`POST /TOPSIS/Calculate`)** | Execute | — | Execute | — |
| **TOPSIS Workspace (`GET /TOPSIS`)** | Read | — | Read | — |
| **Decision & Approval (`GET /DecisionResult`)** | Read | Read | Read | Read |
| **Approve / Reject / Re-evaluate (`POST /DecisionResult/*`)** | Execute | — | — | Execute |
| **Order Allocation LP Simulation (`POST /DecisionResult/AllocateOrder`)** | Execute | Execute | Execute | Execute |
| **Post-Contract KPI Review (`POST /DecisionResult/RecordPostContractReview`)** | Execute | Execute | — | Execute |
| **AI Decision Brief (`POST /DecisionResult/GenerateAiBrief`)** | Execute | Execute | Execute | Execute |
| **AI Override Draft (`POST /DecisionResult/GenerateOverrideDraft`)** | Execute | — | — | Execute |
| **AI RFQ Score Extractor (`POST /Evaluation/AiExtractRfq`)** | Execute | Execute | Execute | — |
| **AI AHP Priority Coach (`POST .../AHP/AiSuggest`)** | Execute | — | Execute | — |
| **Reports (`/Report/*`)** | Generate & Download | — | — | Generate & Download |
| **User Management (`/User/*`)** | Full CRUD | — | — | — |
| **Audit Logs & Export (`/AuditLog`, `ExportCsv`, `ExportExcel`)** | Read & Export | — | — | — |
| **Topbar Notifications & UI Language (`GET /Notifications/Pending`, `POST /Account/SetLanguage`)** | All signed-in | All signed-in | All signed-in | All signed-in |
| **Integration REST API (`/api/v1/*`)** | Auth / API Key | Auth / API Key | Auth / API Key | Auth / API Key |

---

## 3. Live Cookie Principal & Security Stamp Validation (F04)

To prevent stale privilege retention after account lock/deactivation, role demotion, or password reset:
1. At sign-in (`AccountController.Login`), the cookie includes claim `dss:security_stamp` computed by `UserCookieSecurityStamp.Compute(user)` (SHA-256 over `UserId`, `Status`, `Role`, and `PasswordHash`).
2. On every authenticated HTTP request, `CookieAuthenticationOptions.Events.OnValidatePrincipal` in `Program.cs` queries the user row (`AsNoTracking`):
   - **Account Deleted, `Locked`, `Inactive`, or Password Changed:** `context.RejectPrincipal()` and `HttpContext.SignOutAsync(...)` immediately revoke the session and redirect the user to `/Account/Login`.
   - **Role or Full Name Updated (while `Active` and password unchanged):** Claims are rebuilt in-place (`context.ReplacePrincipal(...)` + `context.ShouldRenew = true`) so role changes take effect on the very next request without requiring a manual sign-out.

---

## 4. Aggregate Concurrency Protocol (F03)

Because `EvaluationScores`, `AHPPairwiseComparisons`, `AHPResults`, `AHPCriteriaWeights`, `TOPSISResults`, and `Approvals` are child entities of `EvaluationBatch`, checking `RowVersion` only when `EvaluationBatch` properties change is insufficient.

All mutations to a batch or its child tables follow a unified protocol via `BatchConcurrencyHelper`:
1. Every form (`Evaluation/Save`, `AHP/Save`, `AHP/Calculate`, `TOPSIS/Calculate`, `DecisionResult/Approve`, `DecisionResult/Reject`, `DecisionResult/Reevaluate`, `EvaluationBatch/Edit`, `EvaluationBatch/Start`, `EvaluationBatch/Cancel`) embeds `<input type="hidden" name="rowVersion" value="..." />`.
2. Inside the database transaction, `BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync` executes an atomic `UPDATE dbo.EvaluationBatches SET Status = @newStatus WHERE BatchID = @batchId AND RowVersion = @expectedRowVersion`.
3. On SQL Server, this `UPDATE` acquires an exclusive row lock (`X` lock) on the parent `EvaluationBatch` row for the duration of the transaction and increments `RowVersion`, serializing concurrent child writes and immediately failing any stale writer with `DbUpdateConcurrencyException` $\rightarrow$ `BusinessRuleException`.

---

## 5. Multi-Round Decision History & Frozen Snapshots (F05, F06)

- **Append-Only Decision History (`Approvals`):**
  - `Reject`, `RequestReevaluation`, and `Approve` append immutable records to `Approvals`.
  - Subsequent score or AHP edits during `Evaluating` never call `RemoveRange` on prior `Approvals`; instead, non-final records from earlier edits are annotated as `[Superseded at ...]`.
- **Self-Contained Frozen Snapshots (`BatchRoundSnapshots`):**
  - Both `RequestReevaluation` and `FinalApproval` serialize a `BatchRoundSnapshotData` (`SchemaVersion = 2`) payload containing all supplier codes/names, criterion codes/names/types/units, raw score matrix, AHP weights and consistency metrics, TOPSIS matrices, ranking, and sensitivity stability.
  - Once a batch is `Completed`, `DecisionResultService` and `ReportService` reconstruct all screens and PDF/Excel exports from the frozen snapshot so master-data renames never alter historical records.

---

## 6. AI Copilot Governance & Statistical Diagnostics (v1.8.0)

- **Multi-Provider Transport & Zero-Retention:**
  - `MultiProviderAiTransport` resolves providers in priority (`Gemini` Interactions v1 with `"store": false` and legacy model normalization to `"gemini-4-hydrogen"`, `OpenAiCompatible`/Ollama, or built-in deterministic fallback).
- **Human-in-the-Loop Non-Persistence:**
  - All AI advisory endpoints require CSRF validation (`[ValidateAntiForgeryToken]`), honor role `[Authorize]` gates, log structured usage via `AuditActions` (`GenerateAiDecisionBrief`, `GenerateAiOverrideDraft`, `ExtractAiRfqScores`, `SuggestAiAhpMatrix`), and never commit scores, weights, or approvals without explicit user submission.
- **Zero-Key Analytical Parity:**
  - Evaluator consensus divergence ($D_k$), AHP transitivity cycle checks, and supplier OLS trend + risk scoring (`0..100`) run 100% locally in deterministic C# services without external network dependencies.

---

## 7. Multi-Sourcing Allocation, Post-Contract Governance & Enterprise Integrations (v1.9.0)

- **Multi-Sourcing LP Simulator (`OrderAllocationService`):**
  - Any signed-in reviewer on `/DecisionResult` can run `POST /DecisionResult/AllocateOrder` with demand, per-supplier floor/capacity bounds, maximum share cap (`MaxSupplierSharePercent`), budget ceiling, and weighted lead-time cap. Every simulation is logged under `AuditActions.SimulateOrderAllocation`.
- **Post-Contract KPI Reviews (`PostContractReviews`):**
  - Once an evaluation batch reaches `Completed`, `Administrator`, `Manager`, and `PurchasingStaff` can submit post-contract execution metrics (`OTD`, `Quality`, `Price Compliance`, `Service Responsiveness`) via `POST /DecisionResult/RecordPostContractReview` (logged under `AuditActions.RecordPostContractReview` and protected by trigger `TR_PostContractReviews_ValidateCompletedBatch`), feeding back into `/Supplier/Details/{id}` risk scoring.
- **Enterprise Integrations, Exports & Security Hardening:**
  - `OutboundWebhookDispatcher` signs webhook payloads (`X-DSS-Signature-256`) using HMAC-SHA256 for lifecycle events when enabled via `Webhooks:Enabled`.
  - `/AuditLog/ExportCsv` and `/AuditLog/ExportExcel` are restricted to `Administrator`, enforce formula-injection neutralization (`SanitizeSpreadsheetCell`), log `AuditActions.ExportAuditLogs`, and inherit `FromDate`/`ToDate` filtering.
  - Per-request Base64Url CSP nonces (`CspExtensions`), `Clear-Site-Data` on `POST /Account/Logout`, `IDistributedCache` backing for login lockout/dashboard summaries, `App_Data/keys` DataProtection key persistence, Topbar notifications (`GET /Notifications/Pending`), and cookie-based `EN | VI` localization (`SupplierSelectionDSS.Lang`, defaulting to `en`) harden production readiness.
