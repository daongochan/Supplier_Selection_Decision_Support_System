/**
 * Decision Result Page Interactions:
 * 1. Approval override validation & notes synchronization
 * 2. Sensitivity Analysis Chart.js visualization
 * 3. Interactive What-If TOPSIS Weight Simulator (proportional rebalancing + real-time Chart.js)
 * 4. Round-to-Round Comparison (Diff)
 */
(function () {
    "use strict";

    const NUMERICAL_EPSILON = 1e-12;
    const TIE_TOLERANCE = 1e-6;

    function parseJsonElement(id) {
        const el = document.getElementById(id);
        if (!el) return null;
        try {
            return JSON.parse(el.textContent || "null");
        } catch (e) {
            return null;
        }
    }

    // =========================================================
    // 1. APPROVAL OVERRIDE VALIDATION
    // =========================================================
    function initApprovalForm() {
        const radios = document.querySelectorAll('input[name="supplierId"]');
        const notesBadge = document.getElementById("rankWarningBadge");
        const notesInput = document.getElementById("approvalNotesInput");
        const form = document.getElementById("approvalForm");
        const rejectForm = document.getElementById("rejectForm");
        const reevaluateForm = document.getElementById("reevaluateForm");
        const rejectNotesHidden = document.getElementById("rejectNotesHidden");
        const reevaluateNotesHidden = document.getElementById("reevaluateNotesHidden");

        function syncSecondaryNotes() {
            const val = notesInput ? notesInput.value : "";
            if (rejectNotesHidden) rejectNotesHidden.value = val;
            if (reevaluateNotesHidden) reevaluateNotesHidden.value = val;
        }

        if (notesInput) {
            notesInput.addEventListener("input", syncSecondaryNotes);
        }
        if (rejectForm) {
            rejectForm.addEventListener("submit", syncSecondaryNotes);
        }
        if (reevaluateForm) {
            reevaluateForm.addEventListener("submit", syncSecondaryNotes);
        }

        function updateNotesRequirement() {
            const selectedRadio = document.querySelector('input[name="supplierId"]:checked');
            if (!selectedRadio) return;
            const label = selectedRadio.closest(".decision-supplier-option");
            const rankEl = label ? label.querySelector(".decision-supplier-rank") : null;
            const isRank1 = Boolean(rankEl && rankEl.textContent.includes("#1"));

            if (isRank1) {
                if (notesBadge) notesBadge.style.display = "none";
                if (notesInput) {
                    notesInput.removeAttribute("required");
                    notesInput.setCustomValidity("");
                }
            } else {
                if (notesBadge) notesBadge.style.display = "inline-flex";
                if (notesInput) {
                    notesInput.setAttribute("required", "required");
                    if (!notesInput.value.trim()) {
                        notesInput.setCustomValidity("Justification is required when selecting a non-Rank-1 supplier.");
                    } else {
                        notesInput.setCustomValidity("");
                    }
                }
            }
        }

        radios.forEach(function (r) {
            r.addEventListener("change", updateNotesRequirement);
        });
        if (notesInput) {
            notesInput.addEventListener("input", updateNotesRequirement);
        }
        updateNotesRequirement();

        if (form) {
            form.addEventListener("submit", function (e) {
                updateNotesRequirement();
                const selectedRadio = document.querySelector('input[name="supplierId"]:checked');
                if (!selectedRadio) return;
                const label = selectedRadio.closest(".decision-supplier-option");
                const rankEl = label ? label.querySelector(".decision-supplier-rank") : null;
                const isRank1 = Boolean(rankEl && rankEl.textContent.includes("#1"));
                if (!isRank1 && (!notesInput || !notesInput.value.trim())) {
                    e.preventDefault();
                    if (notesInput) {
                        notesInput.reportValidity();
                        notesInput.focus();
                    }
                }
            });
        }
    }

    // =========================================================
    // 2. SENSITIVITY ANALYSIS CHART
    // =========================================================
    function initSensitivityChart() {
        const canvas = document.getElementById("sensitivityChartCanvas");
        const data = parseJsonElement("sensitivityChartData");
        if (!canvas || !data || typeof window.Chart !== "function") return;

        const colors = (data.stableCounts || []).map(function (count, idx) {
            const total = (data.totalCounts && data.totalCounts[idx]) || 4;
            if (count >= total) return "rgba(21, 128, 61, 0.85)";
            if (count >= Math.ceil(total / 2)) return "rgba(217, 119, 6, 0.85)";
            return "rgba(185, 28, 28, 0.85)";
        });

        new window.Chart(canvas, {
            type: "bar",
            data: {
                labels: data.labels || [],
                datasets: [{
                    label: "Stable Scenarios (out of 4)",
                    data: data.stableCounts || [],
                    backgroundColor: colors,
                    borderRadius: 6,
                    maxBarThickness: 28
                }]
            },
            options: {
                indexAxis: "y",
                responsive: true,
                maintainAspectRatio: false,
                plugins: {
                    legend: { display: false },
                    tooltip: {
                        callbacks: {
                            title: function (items) {
                                const idx = items[0] ? items[0].dataIndex : 0;
                                return (data.labels[idx] || "") + " — " + (data.names[idx] || "");
                            },
                            label: function (item) {
                                const idx = item.dataIndex;
                                const total = (data.totalCounts && data.totalCounts[idx]) || 4;
                                return "Stable in " + item.raw + " / " + total + " perturbation scenarios";
                            }
                        }
                    }
                },
                scales: {
                    x: {
                        min: 0,
                        max: 4,
                        ticks: { stepSize: 1 },
                        title: { display: true, text: "Scenarios Retaining Rank #1" }
                    },
                    y: {
                        grid: { display: false }
                    }
                }
            }
        });
    }

    // =========================================================
    // 3. INTERACTIVE WHAT-IF SIMULATOR (TOPSIS IN JS)
    // =========================================================
    function computeTopsis(suppliers, criteria, weights) {
        const m = suppliers.length;
        const n = criteria.length;

        // 1. Vector normalization with maxAbs scaling
        const normalized = Array.from({ length: m }, () => new Array(n).fill(0));
        for (let j = 0; j < n; j++) {
            let maxAbs = 0;
            for (let i = 0; i < m; i++) {
                const a = Math.abs(suppliers[i].scores[j]);
                if (a > maxAbs) maxAbs = a;
            }
            if (maxAbs <= NUMERICAL_EPSILON) {
                continue;
            }
            let scaledSqSum = 0;
            for (let i = 0; i < m; i++) {
                const s = suppliers[i].scores[j] / maxAbs;
                scaledSqSum += s * s;
            }
            const denom = Math.sqrt(scaledSqSum);
            for (let i = 0; i < m; i++) {
                normalized[i][j] = (suppliers[i].scores[j] / maxAbs) / denom;
            }
        }

        // 2. Weighted normalized matrix
        const weighted = Array.from({ length: m }, (_, i) =>
            criteria.map((_, j) => normalized[i][j] * weights[j])
        );

        // 3. PIS & NIS
        const pis = new Array(n);
        const nis = new Array(n);
        for (let j = 0; j < n; j++) {
            const col = weighted.map(r => r[j]);
            const isCost = String(criteria[j].criteriaType || "").toLowerCase() === "cost";
            if (isCost) {
                pis[j] = Math.min.apply(null, col);
                nis[j] = Math.max.apply(null, col);
            } else {
                pis[j] = Math.max.apply(null, col);
                nis[j] = Math.min.apply(null, col);
            }
        }

        // 4. Distances & Closeness Coefficient
        const items = suppliers.map(function (sup, i) {
            let sqP = 0;
            let sqN = 0;
            for (let j = 0; j < n; j++) {
                const dp = weighted[i][j] - pis[j];
                const dn = weighted[i][j] - nis[j];
                sqP += dp * dp;
                sqN += dn * dn;
            }
            const dPlus = Math.sqrt(sqP);
            const dMinus = Math.sqrt(sqN);
            const denom = dPlus + dMinus;
            const cc = denom <= NUMERICAL_EPSILON ? 0 : dMinus / denom;

            return {
                supplierId: sup.supplierId,
                supplierCode: sup.supplierCode,
                supplierName: sup.supplierName,
                baselineRank: sup.baselineRank,
                baselineCloseness: sup.baselineCloseness,
                dPlus,
                dMinus,
                cc,
                rankNo: 1
            };
        });

        // 5. Standard Competition Ranking ("1224") matching TOPSISCalculationService
        items.sort(function (a, b) {
            if (Math.abs(b.cc - a.cc) > 0) return b.cc - a.cc;
            return a.dPlus - b.dPlus;
        });

        for (let r = 0; r < items.length; r++) {
            if (r > 0) {
                const prev = items[r - 1];
                const curr = items[r];
                const ccEq = Math.abs(prev.cc - curr.cc) <= TIE_TOLERANCE;
                const pisEq = Math.abs(prev.dPlus - curr.dPlus) <= TIE_TOLERANCE;
                if (ccEq && pisEq) {
                    curr.rankNo = prev.rankNo;
                    continue;
                }
            }
            items[r].rankNo = r + 1;
        }

        return items;
    }

    function syncSliderCssProps(slider, basePct) {
        const val = parseFloat(slider.value) || 0;
        slider.style.setProperty("--attr-min", slider.min || "0.1");
        slider.style.setProperty("--attr-max", slider.max || "99");
        slider.style.setProperty("--control-value", String(val));
        slider.setAttribute(
            "aria-valuetext",
            val.toFixed(1) + "% (baseline " + basePct.toFixed(1) + "%)"
        );
    }

    function initWhatIfSimulator() {
        const data = parseJsonElement("whatIfDataJson");
        const sliders = Array.from(document.querySelectorAll(".whatif-slider"));
        if (!data || !data.criteria || !data.suppliers || !sliders.length) return;

        const criteria = data.criteria;
        const suppliers = data.suppliers;
        const n = criteria.length;

        let currentWeights = criteria.map(c => Number(c.baseWeight));
        const baselineWeights = currentWeights.slice();

        const sumBadge = document.getElementById("whatIfWeightSumBadge");
        const liveSummary = document.getElementById("whatIfLiveSummary");
        const rankingBody = document.getElementById("whatIfRankingBody");
        const resetBtn = document.getElementById("whatIfResetBtn");
        const equalBtn = document.getElementById("whatIfEqualBtn");
        const chartCanvas = document.getElementById("whatIfChartCanvas");

        const baselineTop = suppliers.slice().sort((a, b) => a.baselineRank - b.baselineRank)[0];

        let whatIfChart = null;
        if (chartCanvas && typeof window.Chart === "function") {
            const orderedBase = suppliers.slice().sort((a, b) => a.baselineRank - b.baselineRank);
            whatIfChart = new window.Chart(chartCanvas, {
                type: "bar",
                data: {
                    labels: orderedBase.map(s => s.supplierCode),
                    datasets: [
                        {
                            label: "Baseline CC",
                            data: orderedBase.map(s => s.baselineCloseness),
                            backgroundColor: "rgba(100, 116, 139, 0.45)",
                            borderRadius: 5,
                            maxBarThickness: 22
                        },
                        {
                            label: "Simulated CC",
                            data: orderedBase.map(s => s.baselineCloseness),
                            backgroundColor: "rgba(29, 78, 216, 0.85)",
                            borderRadius: 5,
                            maxBarThickness: 22
                        }
                    ]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: { position: "top" }
                    },
                    scales: {
                        y: {
                            min: 0,
                            max: 1,
                            title: { display: true, text: "Closeness Coefficient (CC)" }
                        },
                        x: {
                            grid: { display: false }
                        }
                    }
                }
            });
        }

        function updateUiFromWeights() {
            // Sync sliders & percentage readouts
            let sum = 0;
            for (let j = 0; j < n; j++) {
                sum += currentWeights[j];
                const pct = currentWeights[j] * 100.0;
                const slider = sliders[j];
                if (slider) {
                    slider.value = pct.toFixed(1);
                    syncSliderCssProps(slider, baselineWeights[j] * 100.0);
                }
                const pctEl = document.getElementById("whatIfPct_" + j);
                if (pctEl) {
                    pctEl.textContent = pct.toFixed(1) + "%";
                }
            }

            if (sumBadge) {
                sumBadge.textContent = "Sum: " + (sum * 100.0).toFixed(1) + "%";
            }

            // Compute TOPSIS
            const simResults = computeTopsis(suppliers, criteria, currentWeights);

            // Live summary announcement
            if (liveSummary && simResults.length && baselineTop) {
                const simTop = simResults[0];
                const rankChanged = simTop.supplierId !== baselineTop.supplierId;
                liveSummary.className = "whatif-live-summary " + (rankChanged ? "is-shifted" : "is-stable");
                if (rankChanged) {
                    liveSummary.textContent =
                        "⚠ Rank reversal detected: " + simTop.supplierCode + " (" + simTop.supplierName +
                        ") moves to #1 (CC " + simTop.cc.toFixed(4) + "), overtaking baseline #1 " +
                        baselineTop.supplierCode + ".";
                } else {
                    liveSummary.textContent =
                        "✓ Rank #1 remains " + simTop.supplierCode + " (" + simTop.supplierName +
                        ") with simulated CC " + simTop.cc.toFixed(4) + ".";
                }
            }

            // Render ranking table safely using DOM nodes
            if (rankingBody) {
                rankingBody.replaceChildren();
                const frag = document.createDocumentFragment();
                simResults.forEach(function (item) {
                    const tr = document.createElement("tr");
                    if (item.rankNo === 1) {
                        tr.className = "whatif-row-top";
                    }

                    const th = document.createElement("th");
                    th.scope = "row";
                    const codeStrong = document.createElement("strong");
                    codeStrong.textContent = item.supplierCode;
                    const nameSpan = document.createElement("span");
                    nameSpan.className = "table-muted";
                    nameSpan.textContent = item.supplierName;
                    th.appendChild(codeStrong);
                    th.appendChild(document.createTextNode(" "));
                    th.appendChild(nameSpan);

                    const tdSimRank = document.createElement("td");
                    const rankStrong = document.createElement("strong");
                    rankStrong.textContent = "#" + item.rankNo;
                    tdSimRank.appendChild(rankStrong);

                    const rankDelta = item.baselineRank - item.rankNo; // positive means moved up
                    const tdDeltaRank = document.createElement("td");
                    const deltaSpan = document.createElement("span");
                    if (rankDelta > 0) {
                        deltaSpan.className = "whatif-delta-pill delta-up";
                        deltaSpan.textContent = "▲ +" + rankDelta;
                    } else if (rankDelta < 0) {
                        deltaSpan.className = "whatif-delta-pill delta-down";
                        deltaSpan.textContent = "▼ " + rankDelta;
                    } else {
                        deltaSpan.className = "whatif-delta-pill delta-same";
                        deltaSpan.textContent = "= (#" + item.baselineRank + ")";
                    }
                    tdDeltaRank.appendChild(deltaSpan);

                    const tdSimCc = document.createElement("td");
                    tdSimCc.textContent = item.cc.toFixed(6);

                    const tdBaseCc = document.createElement("td");
                    tdBaseCc.textContent = item.baselineCloseness.toFixed(6);

                    const ccDiff = item.cc - item.baselineCloseness;
                    const tdDiffCc = document.createElement("td");
                    tdDiffCc.textContent = (ccDiff >= 0 ? "+" : "") + ccDiff.toFixed(4);
                    tdDiffCc.className = ccDiff > 0.0001 ? "text-success" : (ccDiff < -0.0001 ? "text-danger" : "table-muted");

                    tr.appendChild(th);
                    tr.appendChild(tdSimRank);
                    tr.appendChild(tdDeltaRank);
                    tr.appendChild(tdSimCc);
                    tr.appendChild(tdBaseCc);
                    tr.appendChild(tdDiffCc);
                    frag.appendChild(tr);
                });
                rankingBody.appendChild(frag);
            }

            // Update chart
            if (whatIfChart) {
                const simMap = new Map(simResults.map(r => [r.supplierId, r.cc]));
                const orderedBase = suppliers.slice().sort((a, b) => a.baselineRank - b.baselineRank);
                whatIfChart.data.datasets[1].data = orderedBase.map(s => simMap.get(s.supplierId) || 0);
                whatIfChart.update("none");
            }
        }

        function rebalanceWeights(changedIdx, newPctValue) {
            const clampedW = Math.min(0.99, Math.max(0.001, newPctValue / 100.0));
            const remainingNew = 1.0 - clampedW;

            let remainingOld = 0;
            for (let k = 0; k < n; k++) {
                if (k !== changedIdx) remainingOld += currentWeights[k];
            }

            const next = new Array(n);
            next[changedIdx] = clampedW;
            for (let k = 0; k < n; k++) {
                if (k === changedIdx) continue;
                if (remainingOld > 1e-9) {
                    next[k] = currentWeights[k] * (remainingNew / remainingOld);
                } else {
                    next[k] = remainingNew / (n - 1);
                }
            }

            currentWeights = next;
            updateUiFromWeights();
        }

        sliders.forEach(function (slider) {
            slider.addEventListener("input", function () {
                const idx = parseInt(slider.getAttribute("data-criterion-index"), 10);
                const val = parseFloat(slider.value);
                if (!Number.isNaN(idx) && Number.isFinite(val)) {
                    rebalanceWeights(idx, val);
                }
            });
        });

        if (resetBtn) {
            resetBtn.addEventListener("click", function () {
                currentWeights = baselineWeights.slice();
                updateUiFromWeights();
            });
        }

        if (equalBtn) {
            equalBtn.addEventListener("click", function () {
                currentWeights = new Array(n).fill(1.0 / n);
                updateUiFromWeights();
            });
        }

        updateUiFromWeights();
    }

    // =========================================================
    // 4. ROUND-TO-ROUND COMPARISON (DIFF)
    // =========================================================
    function initRoundDiff() {
        const rounds = parseJsonElement("roundDiffDataJson");
        const selectA = document.getElementById("roundDiffSelectA");
        const selectB = document.getElementById("roundDiffSelectB");
        const crSummaryEl = document.getElementById("roundDiffCrSummary");
        const weightsBody = document.getElementById("roundDiffWeightsBody");
        const rankingBody = document.getElementById("roundDiffRankingBody");

        if (!rounds || rounds.length < 2 || !selectA || !selectB) return;

        const roundMap = new Map(rounds.map(r => [r.roundKey, r]));

        function renderDiff() {
            const roundA = roundMap.get(selectA.value);
            const roundB = roundMap.get(selectB.value);
            if (!roundA || !roundB) return;

            if (crSummaryEl) {
                const crA = roundA.ahpCrValue !== null && roundA.ahpCrValue !== undefined
                    ? Number(roundA.ahpCrValue).toFixed(4) : "—";
                const crB = roundB.ahpCrValue !== null && roundB.ahpCrValue !== undefined
                    ? Number(roundB.ahpCrValue).toFixed(4) : "—";
                let deltaText = "";
                if (roundA.ahpCrValue != null && roundB.ahpCrValue != null) {
                    const diff = Number(roundB.ahpCrValue) - Number(roundA.ahpCrValue);
                    deltaText = " (Δ CR: " + (diff >= 0 ? "+" : "") + diff.toFixed(4) + ")";
                }
                crSummaryEl.textContent =
                    "Comparing Round #" + roundA.roundNumber + " (" + roundA.snapshotType + ", CR = " + crA + ") → " +
                    "Round #" + roundB.roundNumber + " (" + roundB.snapshotType + ", CR = " + crB + ")" + deltaText;
            }

            // Weights diff
            if (weightsBody) {
                weightsBody.replaceChildren();
                const mapA = new Map((roundA.weights || []).map(w => [w.criteriaCode || String(w.criteriaId), w]));
                const mapB = new Map((roundB.weights || []).map(w => [w.criteriaCode || String(w.criteriaId), w]));
                const keys = Array.from(new Set([...mapA.keys(), ...mapB.keys()])).sort();

                const frag = document.createDocumentFragment();
                keys.forEach(function (code) {
                    const wA = mapA.get(code);
                    const wB = mapB.get(code);
                    const valA = wA ? Number(wA.weightValue) : null;
                    const valB = wB ? Number(wB.weightValue) : null;

                    const tr = document.createElement("tr");
                    const th = document.createElement("th");
                    th.scope = "row";
                    const strong = document.createElement("strong");
                    strong.textContent = code;
                    const nameSpan = document.createElement("span");
                    nameSpan.className = "table-muted";
                    nameSpan.textContent = " " + ((wB && wB.criteriaName) || (wA && wA.criteriaName) || "");
                    th.appendChild(strong);
                    th.appendChild(nameSpan);

                    const tdA = document.createElement("td");
                    tdA.textContent = valA !== null ? (valA * 100).toFixed(2) + "%" : "—";

                    const tdB = document.createElement("td");
                    tdB.textContent = valB !== null ? (valB * 100).toFixed(2) + "%" : "—";

                    const tdDelta = document.createElement("td");
                    if (valA !== null && valB !== null) {
                        const dPct = (valB - valA) * 100;
                        tdDelta.textContent = (dPct >= 0 ? "+" : "") + dPct.toFixed(2) + " pp";
                        tdDelta.className = Math.abs(dPct) > 0.01 ? "round-diff-changed" : "table-muted";
                    } else {
                        tdDelta.textContent = "—";
                    }

                    tr.appendChild(th);
                    tr.appendChild(tdA);
                    tr.appendChild(tdB);
                    tr.appendChild(tdDelta);
                    frag.appendChild(tr);
                });
                weightsBody.appendChild(frag);
            }

            // Ranking diff
            if (rankingBody) {
                rankingBody.replaceChildren();
                const mapA = new Map((roundA.ranking || []).map(r => [r.supplierCode || String(r.supplierId), r]));
                const mapB = new Map((roundB.ranking || []).map(r => [r.supplierCode || String(r.supplierId), r]));
                const keys = Array.from(new Set([...mapA.keys(), ...mapB.keys()])).sort(function (a, b) {
                    const rbA = mapB.get(a);
                    const rbB = mapB.get(b);
                    const rA = rbA ? rbA.rankNo : (mapA.get(a) ? mapA.get(a).rankNo : 9999);
                    const rB = rbB ? rbB.rankNo : (mapA.get(b) ? mapA.get(b).rankNo : 9999);
                    return rA - rB || a.localeCompare(b);
                });

                const frag = document.createDocumentFragment();
                keys.forEach(function (code) {
                    const rA = mapA.get(code);
                    const rB = mapB.get(code);

                    const tr = document.createElement("tr");
                    const th = document.createElement("th");
                    th.scope = "row";
                    const strong = document.createElement("strong");
                    strong.textContent = code;
                    const nameSpan = document.createElement("span");
                    nameSpan.className = "table-muted";
                    nameSpan.textContent = " " + ((rB && rB.supplierName) || (rA && rA.supplierName) || "");
                    th.appendChild(strong);
                    th.appendChild(nameSpan);

                    const tdA = document.createElement("td");
                    tdA.textContent = rA ? ("#" + rA.rankNo + " (" + Number(rA.closenessCoefficient).toFixed(4) + ")") : "—";

                    const tdB = document.createElement("td");
                    tdB.textContent = rB ? ("#" + rB.rankNo + " (" + Number(rB.closenessCoefficient).toFixed(4) + ")") : "—";

                    const tdRankDelta = document.createElement("td");
                    if (rA && rB) {
                        const shift = rA.rankNo - rB.rankNo;
                        const span = document.createElement("span");
                        if (shift > 0) {
                            span.className = "whatif-delta-pill delta-up";
                            span.textContent = "▲ +" + shift;
                        } else if (shift < 0) {
                            span.className = "whatif-delta-pill delta-down";
                            span.textContent = "▼ " + shift;
                        } else {
                            span.className = "whatif-delta-pill delta-same";
                            span.textContent = "=";
                        }
                        tdRankDelta.appendChild(span);
                    } else {
                        tdRankDelta.textContent = "—";
                    }

                    const tdCcDelta = document.createElement("td");
                    if (rA && rB) {
                        const ccDiff = Number(rB.closenessCoefficient) - Number(rA.closenessCoefficient);
                        tdCcDelta.textContent = (ccDiff >= 0 ? "+" : "") + ccDiff.toFixed(4);
                        tdCcDelta.className = ccDiff > 0.0001 ? "text-success" : (ccDiff < -0.0001 ? "text-danger" : "table-muted");
                    } else {
                        tdCcDelta.textContent = "—";
                    }

                    tr.appendChild(th);
                    tr.appendChild(tdA);
                    tr.appendChild(tdB);
                    tr.appendChild(tdRankDelta);
                    tr.appendChild(tdCcDelta);
                    frag.appendChild(tr);
                });
                rankingBody.appendChild(frag);
            }
        }

        selectA.addEventListener("change", renderDiff);
        selectB.addEventListener("change", renderDiff);
        renderDiff();
    }

    // =========================================================
    // 5. CROSS-METHOD CHART & ACCESSIBLE TABS
    // =========================================================
    function initCrossMethodTabs() {
        document.querySelectorAll('[data-dss-tabs]').forEach(function (container) {
            const tabs = Array.from(container.querySelectorAll('[role="tab"]'));
            const panels = Array.from(container.querySelectorAll(':scope > [role="tabpanel"]'));
            if (!tabs.length || !panels.length) return;

            function activateTab(targetTab, focusTab) {
                const targetPanelId = targetTab.getAttribute("data-tab-target");
                tabs.forEach(function (tab) {
                    const selected = tab === targetTab;
                    tab.setAttribute("aria-selected", selected ? "true" : "false");
                    tab.toggleAttribute("focusgroupstart", selected);
                });

                panels.forEach(function (panel) {
                    const isTarget = panel.id === targetPanelId;
                    if (isTarget) {
                        panel.removeAttribute("hidden");
                        panel.setAttribute("tabindex", "0");
                    } else {
                        panel.setAttribute("hidden", "until-found");
                        panel.removeAttribute("tabindex");
                    }
                });

                if (typeof targetTab.scrollIntoView === "function") {
                    targetTab.scrollIntoView({ block: "nearest", inline: "nearest" });
                }
                if (focusTab) {
                    targetTab.focus();
                }
            }

            tabs.forEach(function (tab, index) {
                tab.addEventListener("click", function () {
                    activateTab(tab, false);
                });
                tab.addEventListener("keydown", function (event) {
                    let nextIdx = -1;
                    if (event.key === "ArrowRight") nextIdx = (index + 1) % tabs.length;
                    else if (event.key === "ArrowLeft") nextIdx = (index - 1 + tabs.length) % tabs.length;
                    else if (event.key === "Home") nextIdx = 0;
                    else if (event.key === "End") nextIdx = tabs.length - 1;
                    if (nextIdx >= 0) {
                        event.preventDefault();
                        activateTab(tabs[nextIdx], true);
                    }
                });
            });

            panels.forEach(function (panel) {
                panel.addEventListener("beforematch", function () {
                    const matching = tabs.find(t => t.getAttribute("data-tab-target") === panel.id);
                    if (matching) activateTab(matching, false);
                });
            });
        });
    }

    function initCrossMethodChart() {
        const canvas = document.getElementById("crossMethodChartCanvas");
        const data = parseJsonElement("crossMethodChartData");
        if (!canvas || !data || typeof window.Chart !== "function") return;

        new window.Chart(canvas, {
            type: "bar",
            data: {
                labels: data.labels || [],
                datasets: [
                    {
                        label: "AHP-TOPSIS (CC)",
                        data: data.ahpTopsisCc || [],
                        backgroundColor: "rgba(15, 23, 42, 0.85)",
                        borderRadius: 4
                    },
                    {
                        label: "Hybrid-TOPSIS (CC)",
                        data: data.hybridTopsisCc || [],
                        backgroundColor: "rgba(29, 78, 216, 0.80)",
                        borderRadius: 4
                    },
                    {
                        label: "Entropy-TOPSIS (CC)",
                        data: data.entropyTopsisCc || [],
                        backgroundColor: "rgba(14, 165, 233, 0.75)",
                        borderRadius: 4
                    },
                    {
                        label: "AHP-VIKOR (1 - Q)",
                        data: data.vikorClosenessEquiv || [],
                        backgroundColor: "rgba(180, 83, 9, 0.80)",
                        borderRadius: 4
                    }
                ]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                plugins: {
                    legend: { position: "top" }
                },
                scales: {
                    y: {
                        min: 0,
                        max: 1,
                        title: { display: true, text: "Normalized Proximity / Score (Higher = Better)" }
                    },
                    x: {
                        grid: { display: false }
                    }
                }
            }
        });
    }

    function initAiDecisionCopilot() {
        const briefBtn = document.getElementById("generateAiBriefBtn");
        const progressEl = document.getElementById("aiBriefProgress");
        const statusEl = document.getElementById("aiBriefStatus");
        const panelEl = document.getElementById("aiBriefPanel");
        const tokenInput = document.querySelector('#aiBriefTokenForm input[name="__RequestVerificationToken"]')
            || document.querySelector('#approvalForm input[name="__RequestVerificationToken"]');

        if (briefBtn && panelEl) {
            briefBtn.addEventListener("click", async function () {
                const url = briefBtn.getAttribute("data-brief-url");
                if (!url) return;

                briefBtn.disabled = true;
                if (progressEl) progressEl.hidden = false;
                if (statusEl) statusEl.textContent = "Synthesizing verified AHP, TOPSIS, sensitivity, and cross-method results...";

                try {
                    const body = new FormData();
                    if (tokenInput) {
                        body.append("__RequestVerificationToken", tokenInput.value);
                    }

                    const resp = await fetch(url, { method: "POST", body: body });
                    const payload = await resp.json();
                    if (!resp.ok) {
                        if (statusEl) statusEl.textContent = payload.message || "Unable to generate AI executive brief.";
                        return;
                    }

                    const badgeEl = document.getElementById("aiBriefProviderBadge");
                    const headlineEl = document.getElementById("aiBriefHeadline");
                    const summaryEl = document.getElementById("aiBriefSummary");
                    const robustEl = document.getElementById("aiBriefRobustness");
                    const crossEl = document.getElementById("aiBriefCrossMethod");
                    const driversList = document.getElementById("aiBriefDriversList");
                    const risksList = document.getElementById("aiBriefRisksList");
                    const actionNoteEl = document.getElementById("aiBriefActionNote");

                    if (badgeEl) badgeEl.textContent = (payload.providerLabel || "Analytical Copilot") + (payload.modelName ? " · " + payload.modelName : "");
                    if (headlineEl) headlineEl.textContent = payload.executiveHeadline || "";
                    if (summaryEl) summaryEl.textContent = payload.executiveSummary || "";
                    if (robustEl) robustEl.textContent = payload.robustnessVerdict || "";
                    if (crossEl) crossEl.textContent = payload.crossMethodVerdict || "";
                    if (actionNoteEl) actionNoteEl.textContent = payload.recommendedActionNote || "";

                    const populateList = (ul, items) => {
                        if (!ul) return;
                        ul.replaceChildren();
                        (items || []).forEach(function (txt) {
                            const li = document.createElement("li");
                            li.textContent = txt;
                            ul.appendChild(li);
                        });
                    };

                    populateList(driversList, payload.topSupplierDrivers);
                    populateList(risksList, payload.tradeOffRisks);

                    panelEl.hidden = false;
                    if (statusEl) {
                        statusEl.textContent = payload.usedFallback && payload.fallbackNotice
                            ? "Completed using verified offline fallback (" + payload.fallbackNotice + ")."
                            : "Executive Decision Brief ready.";
                    }
                } catch {
                    if (statusEl) statusEl.textContent = "Network error while generating executive brief.";
                } finally {
                    briefBtn.disabled = false;
                    if (progressEl) progressEl.hidden = true;
                }
            });
        }

        const draftBtn = document.getElementById("aiDraftNotesBtn");
        const notesInput = document.getElementById("approvalNotesInput");
        const draftStatus = document.getElementById("aiDraftNotesStatus");
        if (draftBtn && notesInput) {
            draftBtn.addEventListener("click", async function () {
                const url = draftBtn.getAttribute("data-draft-url");
                const selectedRadio = document.querySelector('input[name="supplierId"]:checked');
                if (!url || !selectedRadio) {
                    if (draftStatus) draftStatus.textContent = "Select a supplier above before drafting justification.";
                    return;
                }

                draftBtn.disabled = true;
                if (draftStatus) draftStatus.textContent = "Drafting justification from peer score advantages...";

                try {
                    const body = new FormData();
                    body.append("selectedSupplierId", selectedRadio.value);
                    if (tokenInput) {
                        body.append("__RequestVerificationToken", tokenInput.value);
                    }

                    const resp = await fetch(url, { method: "POST", body: body });
                    const payload = await resp.json();
                    if (!resp.ok) {
                        if (draftStatus) draftStatus.textContent = payload.message || "Unable to draft AI justification.";
                        return;
                    }

                    notesInput.value = payload.draftJustification || "";
                    notesInput.dispatchEvent(new Event("input", { bubbles: true }));
                    notesInput.focus();
                    if (draftStatus) {
                        draftStatus.textContent = "AI draft inserted (" + (payload.providerLabel || "Copilot") + "). Review or edit before approving.";
                    }
                } catch {
                    if (draftStatus) draftStatus.textContent = "Failed to generate AI justification draft.";
                } finally {
                    draftBtn.disabled = false;
                }
            });
        }
    }

    function initOrderAllocationOptimizer() {
        const form = document.getElementById("orderAllocForm");
        const initialScript = document.getElementById("orderAllocInitialJson");
        const defaultScript = document.getElementById("orderAllocDefaultJson");
        if (!form || !defaultScript) return;

        let defaultReq = null;
        let currentResult = null;
        try {
            defaultReq = JSON.parse(defaultScript.textContent || "null");
            currentResult = initialScript ? JSON.parse(initialScript.textContent || "null") : null;
        } catch {
            return;
        }

        const demandInput = document.getElementById("allocDemandInput");
        const shareInput = document.getElementById("allocShareInput");
        const stepInput = document.getElementById("allocStepInput");
        const integerInput = document.getElementById("allocIntegerInput");
        const budgetInput = document.getElementById("allocBudgetInput");
        const solveBtn = document.getElementById("orderAllocSolveBtn");
        const csvBtn = document.getElementById("orderAllocCsvBtn");
        const statusEl = document.getElementById("orderAllocStatus");
        const tvpEl = document.getElementById("allocTvpVal");
        const retentionEl = document.getElementById("allocTvpRetention");
        const costEl = document.getElementById("allocCostVal");
        const costDeltaEl = document.getElementById("allocCostDelta");
        const countEl = document.getElementById("allocCountVal");
        const weightedCcEl = document.getElementById("allocWeightedCcVal");
        const hhiEl = document.getElementById("allocHhiVal");
        const hhiBandEl = document.getElementById("allocHhiBand");
        const tbody = document.getElementById("orderAllocTableBody");

        function collectRequestPayload() {
            const demand = Math.max(0.01, Number(demandInput?.value || defaultReq.totalDemand || 1000));
            const sharePct = Math.min(100, Math.max(1, Number(shareInput?.value || 100)));
            const requireInt = Boolean(integerInput?.checked);
            const rawStep = Number(stepInput?.value || defaultReq.quantityStep || 0.01);
            const stepVal = requireInt ? 1 : (Number.isFinite(rawStep) && rawStep > 0 ? rawStep : 0.01);
            const budgetRaw = budgetInput?.value?.trim();
            const budgetVal = budgetRaw ? Number(budgetRaw) : null;

            const suppliers = [];
            if (tbody) {
                tbody.querySelectorAll("tr[data-supplier-id]").forEach(function (tr) {
                    const supplierId = Number(tr.getAttribute("data-supplier-id"));
                    const baseSup = (defaultReq.suppliers || []).find(s => s.supplierId === supplierId);
                    if (!baseSup) return;

                    const priceInput = tr.querySelector(".js-alloc-price");
                    const rawPrice = Number(priceInput?.value ?? baseSup.unitPrice);
                    const priceVal = Number.isFinite(rawPrice) && rawPrice > 0 ? rawPrice : 0;
                    const minVal = Math.max(0, Number(tr.querySelector(".js-alloc-min")?.value ?? baseSup.minQuantity));
                    const capVal = Math.max(0, Number(tr.querySelector(".js-alloc-cap")?.value ?? baseSup.maxCapacity));

                    suppliers.push({
                        supplierId: baseSup.supplierId,
                        supplierCode: baseSup.supplierCode,
                        supplierName: baseSup.supplierName,
                        rankNo: baseSup.rankNo,
                        closenessCoefficient: baseSup.closenessCoefficient,
                        unitPrice: priceVal,
                        hasVerifiedUnitPrice: priceVal > 0,
                        leadTimeDays: baseSup.leadTimeDays || 0,
                        minQuantity: minVal,
                        maxCapacity: capVal
                    });
                });
            }

            return {
                totalDemand: demand,
                maxSupplierSharePercent: sharePct,
                quantityStep: stepVal,
                requireIntegerQuantities: requireInt,
                quantityUnit: defaultReq.quantityUnit || "unit",
                budgetCeiling: budgetVal !== null && Number.isFinite(budgetVal) && budgetVal > 0 ? budgetVal : null,
                suppliers: suppliers
            };
        }

        function renderResult(res) {
            if (!res) return;
            currentResult = res;

            if (!res.isFeasible) {
                if (statusEl) {
                    const stLabel = res.solverStatus ? "[" + res.solverStatus + "] " : "";
                    statusEl.textContent = stLabel + "Simulation not feasible: " + (res.infeasibilityReason || "Adjust demand, step, capacity, or diversification cap.");
                }
                if (tbody) {
                    tbody.querySelectorAll("tr[data-supplier-id]").forEach(function (tr) {
                        const qtyCell = tr.querySelector(".js-alloc-qty");
                        const shareCell = tr.querySelector(".js-alloc-share");
                        const costCell = tr.querySelector(".js-alloc-line-cost");
                        const bindCell = tr.querySelector(".js-alloc-binding");
                        if (qtyCell) qtyCell.textContent = "0.00";
                        if (shareCell) shareCell.textContent = "0.0%";
                        if (costCell) costCell.textContent = "0.00";
                        if (bindCell) {
                            bindCell.replaceChildren();
                            const badge = document.createElement("span");
                            badge.className = "status-pill status-draft";
                            badge.textContent = "Infeasible";
                            bindCell.appendChild(badge);
                        }
                    });
                }
                return;
            }

            if (tvpEl) tvpEl.textContent = Number(res.totalValueOfPurchasing || 0).toFixed(2);
            if (retentionEl) retentionEl.textContent = Number(res.tvpRetentionPercent || 0).toFixed(1) + "% vs #1 single-source";
            if (costEl) costEl.textContent = Number(res.totalProcurementCost || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
            if (costDeltaEl) {
                const delta = Number(res.costDeltaVsSingleSource || 0);
                const sign = delta > 0 ? "+" : "";
                costDeltaEl.textContent = "Delta vs #1: " + sign + delta.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
            }
            if (countEl) countEl.textContent = String(res.activeSuppliersAwarded || 0);
            if (weightedCcEl) weightedCcEl.textContent = Number(res.weightedAverageCloseness || 0).toFixed(4);
            if (hhiEl) hhiEl.textContent = Number(res.herfindahlHirschmanIndex || 0).toFixed(1);
            if (hhiBandEl) hhiBandEl.textContent = res.concentrationBand || "";

            if (tbody && Array.isArray(res.allocations)) {
                res.allocations.forEach(function (item) {
                    const tr = tbody.querySelector('tr[data-supplier-id="' + item.supplierId + '"]');
                    if (!tr) return;

                    const qtyCell = tr.querySelector(".js-alloc-qty");
                    const shareCell = tr.querySelector(".js-alloc-share");
                    const costCell = tr.querySelector(".js-alloc-line-cost");
                    const bindCell = tr.querySelector(".js-alloc-binding");

                    if (qtyCell) {
                        qtyCell.replaceChildren();
                        const strong = document.createElement("strong");
                        strong.textContent = Number(item.allocatedQuantity || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
                        qtyCell.appendChild(strong);
                    }
                    if (shareCell) {
                        shareCell.textContent = Number(item.allocatedSharePercent || 0).toFixed(1) + "%";
                    }
                    if (costCell) {
                        costCell.textContent = Number(item.lineCost || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
                    }
                    if (bindCell) {
                        bindCell.replaceChildren();
                        const badge = document.createElement("span");
                        badge.className = "status-pill " + (item.allocatedQuantity > 0 ? "status-completed" : "status-draft");
                        badge.textContent = item.bindingStatus || "Not Awarded";
                        bindCell.appendChild(badge);
                    }
                });
            }

            if (statusEl) {
                const modeNote = "Simulation Only · " + (res.solverStatus || "Optimal") + " (step " + Number(res.quantityStepUsed || 0.01).toFixed(2) + " " + (res.quantityUnit || "unit") + ")";
                const priceWarn = res.hasUnverifiedPrices ? " · Note: missing verified prices defaulted to 0" : "";
                statusEl.textContent = modeNote + ": Split across " + res.activeSuppliersAwarded + " supplier(s) · HHI " + Number(res.herfindahlHirschmanIndex || 0).toFixed(1) + " (" + res.concentrationBand + ")." + priceWarn;
            }
        }

        async function runSolve() {
            const url = form.getAttribute("data-alloc-url");
            if (!url || !solveBtn) return;

            const payload = collectRequestPayload();
            const tokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
            solveBtn.disabled = true;
            if (statusEl) statusEl.textContent = "Solving Multi-Sourcing Linear Programming model...";

            try {
                const headers = {
                    "Content-Type": "application/json",
                    "Accept": "application/json"
                };
                if (tokenInput) {
                    headers["RequestVerificationToken"] = tokenInput.value;
                }

                const resp = await fetch(url, {
                    method: "POST",
                    headers: headers,
                    credentials: "same-origin",
                    body: JSON.stringify(payload)
                });
                const data = await resp.json();
                if (!resp.ok) {
                    if (statusEl) statusEl.textContent = data.message || "Unable to optimize order allocation.";
                    return;
                }
                renderResult(data);
            } catch {
                if (statusEl) statusEl.textContent = "Network error communicating with LP optimization endpoint.";
            } finally {
                solveBtn.disabled = false;
            }
        }

        form.addEventListener("submit", function (event) {
            event.preventDefault();
            runSolve();
        });

        form.querySelectorAll(".order-alloc-preset-btn").forEach(function (btn) {
            btn.addEventListener("click", function () {
                const preset = btn.getAttribute("data-share-preset");
                if (shareInput && preset) {
                    shareInput.value = preset;
                    runSolve();
                }
            });
        });

        if (csvBtn) {
            csvBtn.addEventListener("click", function () {
                if (!currentResult || !currentResult.isFeasible || !Array.isArray(currentResult.allocations)) return;
                function safeCsv(v) {
                    let s = String(v == null ? "" : v);
                    if (/^[=+\-@\t\r]/.test(s)) s = "'" + s;
                    return '"' + s.replace(/"/g, '""') + '"';
                }
                const rows = [
                    ["SupplierCode", "SupplierName", "Rank", "CC", "UnitPrice", "AllocatedQty", "SharePercent", "LineCost", "BindingStatus", "SolverStatus", "QuantityStep", "SimulationOnly"]
                ];
                currentResult.allocations.forEach(function (a) {
                    rows.push([
                        a.supplierCode,
                        a.supplierName,
                        a.rankNo,
                        a.closenessCoefficient,
                        a.unitPrice,
                        a.allocatedQuantity,
                        a.allocatedSharePercent,
                        a.lineCost,
                        a.bindingStatus,
                        currentResult.solverStatus || "Optimal",
                        currentResult.quantityStepUsed ?? 0.01,
                        currentResult.isSimulationOnly !== false ? "true" : "false"
                    ]);
                });
                const csvContent = rows.map(r => r.map(safeCsv).join(",")).join("\n");
                const blob = new Blob([csvContent], { type: "text/csv;charset=utf-8;" });
                const link = document.createElement("a");
                link.href = URL.createObjectURL(blob);
                link.download = "order_allocation_split.csv";
                document.body.appendChild(link);
                link.click();
                document.body.removeChild(link);
                URL.revokeObjectURL(link.href);
            });
        }
    }

    function initPostContractDeliverySync() {
        const deliverySelect = document.getElementById("pcDeliveryId");
        const supplierHidden = document.getElementById("pcSupplierIdHidden");
        const periodInput = document.getElementById("pcReviewPeriod");
        if (!deliverySelect) return;

        function syncSelection() {
            const opt = deliverySelect.options[deliverySelect.selectedIndex];
            if (!opt) return;
            const supId = opt.getAttribute("data-supplier-id");
            const period = opt.getAttribute("data-period");
            if (supplierHidden && supId) supplierHidden.value = supId;
            if (periodInput && !periodInput.value.trim() && period) periodInput.value = period;
        }

        deliverySelect.addEventListener("change", syncSelection);
        syncSelection();
    }

    document.addEventListener("DOMContentLoaded", function () {
        initApprovalForm();
        initSensitivityChart();
        initWhatIfSimulator();
        initRoundDiff();
        initCrossMethodTabs();
        initCrossMethodChart();
        initAiDecisionCopilot();
        initOrderAllocationOptimizer();
        initPostContractDeliverySync();
    });
})();
