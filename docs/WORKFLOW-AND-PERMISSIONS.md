# Supplier Selection DSS — Workflow, Permissions & Concurrency Architecture

**Repository:** `https://github.com/daongochan/Supplier_Selection_Decision_Support_System`

**Branch:** `fix/decision-integrity-and-readiness`

**Updated:** 2026-12-16 (v1.9.1 Audit Remediation)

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
| **Post-Contract Delivery Confirmation & KPI (`POST /DecisionResult/ConfirmContractDelivery`, `RecordPostContractReview`)** | Execute (`Administrator`, `Manager` for Split Award / Delivery Confirm; all 3 except `Expert` for Verified KPI on Confirmed Delivery) | Execute | — | Execute |
| **AI Decision Brief (`POST /DecisionResult/GenerateAiBrief`)** | Execute | Execute | Execute | Execute |
| **AI Override Draft (`POST /DecisionResult/GenerateOverrideDraft`)** | Execute | — | — | Execute |
| **AI RFQ Score Extractor (`POST /Evaluation/AiExtractRfq`)** | Execute | Execute | Execute | — |
| **AI AHP Priority Coach (`POST .../AHP/AiSuggest`)** | Execute | — | Execute | — |
| **Reports (`/Report/*`)** | Generate & Download | — | — | Generate & Download |
| **User Management (`/User/*`)** | Full CRUD | — | — | — |
| **Audit Logs & Export (`/AuditLog`, `ExportCsv`, `ExportExcel`)** | Read & Export | — | — | — |
| **Topbar Notifications & UI Language (`GET /Notifications/Pending`, `POST /Account/SetLanguage`)** | All signed-in | All signed-in | All signed-in | All signed-in |
| **Integration REST API (`/api/v1/*`)** | Cookie Auth / Scoped `X-Api-Key` (`batches:read`, `decisions:read`, `suppliers:scorecard`) | Cookie Auth | Cookie Auth | Cookie Auth |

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

## 6. AI Copilot Governance & Statistical Diagnostics (Updated in F09)

- **Offline-First Safe Default:**
  - `AiCopilot:Provider` defaults to `"Offline"` with `AllowExternalProviders = false` and per-purpose flags (`EnableDecisionBrief`, `EnableOverrideDraft`, `EnableRfqExtraction`, `EnableAhpCoach`, `AllowRawDocumentUpload`) defaulting to `false`. Even when an external `GEMINI_API_KEY` environment variable exists, `MultiProviderAiTransport` refuses external HTTP calls unless both `AllowExternalProviders = true` and an external provider + explicit purpose authorization are active.
  - External payloads default to `MinimizeExternalPayload = true` (strips internal/confidential metadata before calling an authorized external model) and RFQ file extraction always requires explicit human review before persisting scores.
- **Zero-Key Analytical Parity & Risk Disclaimer:**
  - Evaluator consensus divergence ($D_k$), AHP transitivity cycle checks, and supplier OLS trend + composite risk score (`0..100`) run 100% locally. Supplier risk scores are explicitly labeled `IsReferenceIndicatorOnly = true` with methodology disclaimers stating they are analytical reference indicators rather than calibrated default probabilities.

---

## 7. Multi-Sourcing Simulation, Post-Contract Governance & Enterprise Readiness (Updated in F01–F11)

- **Decision Lineage & Immutable Snapshots (`F01`, `F06`):**
  - `DecisionLineageHelper` binds Evaluation Scores, Single/Group AHP weights, Committee weights, and TOPSIS rankings via SHA-256 input fingerprints. Any weight, ballot, mode, score, or criteria mutation invalidates stale downstream AHP/TOPSIS artifacts inside the same transaction and blocks approval.
  - `FinalApproval` snapshots (`BatchRoundSnapshots`, schema v2), `Approvals`, and `AuditLogs` commit atomically; historical PDF/Excel exports strictly block reconciliation-required (`NeedsReconciliation`) batches rather than silently falling back to mutable live master data.
- **Delivery-Backed Post-Contract KPI (`F02`) & Quantized LP Simulation (`F03`):**
  - `PostContractReviews` requires an approved `ContractAwardDeliveries` line (`ConfirmContractDelivery`), rejects un-awarded/unconfirmed suppliers unless a documented Manager/Administrator split-award delivery exists, enforces idempotency (`ClientRequestId`) and `(DeliveryId, ReviewPeriod)` uniqueness, and isolates unverified legacy (`IsVerified = 0`) records from live risk scoring.
  - `OrderAllocationService` uses quantized Branch-and-Bound over Two-Phase Simplex (`QuantityStep = 0.01m` or integer units), validates post-quantization decimal totals/HHI, rejects duplicate suppliers or unverified prices under budget caps, and stays strictly flagged `IsSimulationOnly = true`.
- **Transactional Outbox Webhooks (`F10`), Health Readiness (`F05`), & Multi-Instance Readiness (`F11`):**
  - Webhooks default to `Webhooks:Enabled = false`. When enabled, requires `https://` URLs and HMAC-SHA256 signing secret ($\ge 16$ chars), stages events in `dbo.WebhookOutboxMessages` inside the business transaction with deterministic `X-DSS-Event-Id`, delivers via `WebhookOutboxBackgroundWorker` with bounded exponential backoff, and dead-letters permanently failing deliveries.
  - REST endpoints `/api/v1/batches`, `/api/v1/batches/{batchId}/summary`, and `/api/v1/suppliers/{supplierId}/scorecard` validate active SHA-256 hashed partner keys in `dbo.IntegrationApiClients` per required scope (`401` on revoked/missing key, `403` on missing scope).
  - `/health/live` remains lightweight while `/health`, `/health/ready`, and `/api/v1/health` verify SQL connectivity and all 26 required schema tables (`503` vs `200`) with `X-Correlation-Id` end-to-end propagation.
  - Single-node mode persists DataProtection keys in `App_Data/keys`; enabling `MultiInstance:Enabled = true` enforces SQL `dbo.DataProtectionKeys` (`SqlXmlRepository`), absolute shared reports directory, and atomic SQL lockout counters (`dbo.AuthLoginAttempts`).
