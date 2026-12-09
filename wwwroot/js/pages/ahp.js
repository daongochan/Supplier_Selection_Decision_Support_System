/**
 * AHP Matrix Interactive Pairwise Scale Selection, Reciprocal Calculations,
 * Live RGMM Consistency Preview, Inconsistency Repair Suggestions,
 * Template Loader & Group AHP Tabs/Dialog Controls.
 * Canonical Saaty scale: 1/9, 1/8, 1/7, 1/6, 1/5, 1/4, 1/3, 1/2, 1, 2, 3, 4, 5, 6, 7, 8, 9
 */
(function () {
    "use strict";

    const CONSISTENCY_THRESHOLD = 0.10;

    const SAATY_ORDER = [
        "1/9", "1/8", "1/7", "1/6", "1/5", "1/4", "1/3", "1/2",
        "1",
        "2", "3", "4", "5", "6", "7", "8", "9"
    ];

    const RECIPROCAL_MAP = {
        "1/9": "9",
        "1/8": "8",
        "1/7": "7",
        "1/6": "6",
        "1/5": "5",
        "1/4": "4",
        "1/3": "3",
        "1/2": "2",
        "1": "1",
        "2": "1/2",
        "3": "1/3",
        "4": "1/4",
        "5": "1/5",
        "6": "1/6",
        "7": "1/7",
        "8": "1/8",
        "9": "1/9"
    };

    const DECIMAL_MAP = {
        "1/9": 0.1111,
        "1/8": 0.1250,
        "1/7": 0.1429,
        "1/6": 0.1667,
        "1/5": 0.2000,
        "1/4": 0.2500,
        "1/3": 0.3333,
        "1/2": 0.5000,
        "1": 1.0000,
        "2": 2.0000,
        "3": 3.0000,
        "4": 4.0000,
        "5": 5.0000,
        "6": 6.0000,
        "7": 7.0000,
        "8": 8.0000,
        "9": 9.0000
    };

    const INTENSITY_MAP = {
        "1": "equally",
        "2": "equally to moderately",
        "3": "moderately",
        "4": "moderately to strongly",
        "5": "strongly",
        "6": "strongly to very strongly",
        "7": "very strongly",
        "8": "very strongly to extremely",
        "9": "extremely"
    };

    const RANDOM_INDEX = {
        1: 0.00,
        2: 0.00,
        3: 0.58,
        4: 0.90,
        5: 1.12,
        6: 1.24,
        7: 1.32,
        8: 1.41,
        9: 1.45,
        10: 1.49,
        11: 1.51,
        12: 1.54,
        13: 1.56,
        14: 1.57,
        15: 1.59
    };

    function parseScaleValue(code) {
        if (!code) return null;
        const trimmed = String(code).trim();
        if (!trimmed) return null;
        if (Object.prototype.hasOwnProperty.call(DECIMAL_MAP, trimmed)) {
            return DECIMAL_MAP[trimmed];
        }
        if (trimmed.indexOf("/") > 0) {
            const parts = trimmed.split("/");
            const num = Number(parts[0]);
            const den = Number(parts[1]);
            if (Number.isFinite(num) && Number.isFinite(den) && den > 0) {
                const ratio = num / den;
                return ratio > 0 ? ratio : null;
            }
        }
        const parsed = Number(trimmed);
        return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
    }

    function formatReciprocalCode(code) {
        if (!code) return "—";
        if (Object.prototype.hasOwnProperty.call(RECIPROCAL_MAP, code)) {
            return RECIPROCAL_MAP[code];
        }
        const num = parseScaleValue(code);
        if (!num || num <= 0) return "—";
        const inv = 1.0 / num;
        return inv >= 1 ? inv.toFixed(2) : inv.toFixed(4);
    }

    function getComparisonExplanation(rowName, colName, code) {
        if (!code) return "";
        if (code === "1") {
            return "'" + rowName + "' and '" + colName + "' are equally important (1)";
        }
        if (RECIPROCAL_MAP[code]) {
            if (DECIMAL_MAP[code] > 1) {
                const intensity = INTENSITY_MAP[code] || "more";
                return "'" + rowName + "' is " + intensity + " more important than '" + colName + "' (" + code + ")";
            }
            const reciprocalCode = RECIPROCAL_MAP[code];
            const intensity = INTENSITY_MAP[reciprocalCode] || "more";
            return "'" + colName + "' is " + intensity + " more important than '" + rowName + "' (" + reciprocalCode + ")";
        }

        const val = parseScaleValue(code);
        if (!val) return "";
        if (val > 1) {
            return "Group AIJ: '" + rowName + "' weighted geometric mean " + val.toFixed(2) + "× '" + colName + "'";
        }
        return "Group AIJ: '" + colName + "' weighted geometric mean " + (1 / val).toFixed(2) + "× '" + rowName + "'";
    }

    function calculateAhpFromMatrix(matrix) {
        const n = matrix.length;
        if (n === 0) return null;

        const geom = new Array(n);
        let geomSum = 0;
        for (let i = 0; i < n; i++) {
            let logSum = 0;
            for (let j = 0; j < n; j++) {
                const v = matrix[i][j];
                if (!Number.isFinite(v) || v <= 0) return null;
                logSum += Math.log(v);
            }
            geom[i] = Math.exp(logSum / n);
            geomSum += geom[i];
        }
        if (!Number.isFinite(geomSum) || geomSum <= 1e-12) return null;

        const weights = geom.map(g => g / geomSum);

        let lambdaSum = 0;
        for (let i = 0; i < n; i++) {
            let aw = 0;
            for (let j = 0; j < n; j++) {
                aw += matrix[i][j] * weights[j];
            }
            if (weights[i] <= 1e-12) return null;
            lambdaSum += aw / weights[i];
        }

        const lambdaMax = lambdaSum / n;
        const ci = n <= 1 ? 0.0 : (lambdaMax - n) / (n - 1);
        const ri = Object.prototype.hasOwnProperty.call(RANDOM_INDEX, n) ? RANDOM_INDEX[n] : null;
        if (ri === null) {
            return { n, weights, lambdaMax, ci, ri: null, cr: null, isConsistent: null };
        }

        const cr = (n <= 2 || ri <= 0.0) ? 0.0 : ci / ri;
        const isConsistent = n <= 2 || cr <= CONSISTENCY_THRESHOLD;

        return { n, weights, lambdaMax, ci, ri, cr, isConsistent };
    }

    function cloneMatrix(matrix) {
        return matrix.map(row => row.slice());
    }

    function analyzeInconsistencies(matrix, calc, criteria, codeMatrix) {
        if (!calc || calc.isConsistent !== false || calc.n < 3) {
            return [];
        }

        const n = calc.n;
        const candidates = [];

        for (let i = 0; i < n; i++) {
            for (let j = i + 1; j < n; j++) {
                const currentVal = matrix[i][j];
                const idealRatio = calc.weights[i] / calc.weights[j];
                if (currentVal <= 1e-12 || idealRatio <= 1e-12) continue;

                const logError = Math.abs(Math.log(currentVal) - Math.log(idealRatio));
                const deviationFactor = Math.exp(logError);

                let bestCode = SAATY_ORDER[0];
                let bestDist = Infinity;
                for (let k = 0; k < SAATY_ORDER.length; k++) {
                    const code = SAATY_ORDER[k];
                    const dist = Math.abs(Math.log(DECIMAL_MAP[code]) - Math.log(idealRatio));
                    if (dist < bestDist) {
                        bestDist = dist;
                        bestCode = code;
                    }
                }

                const suggestedVal = DECIMAL_MAP[bestCode];
                if (Math.abs(suggestedVal - currentVal) <= 0.0002) {
                    continue;
                }

                const cloned = cloneMatrix(matrix);
                const recipCode = RECIPROCAL_MAP[bestCode];
                cloned[i][j] = suggestedVal;
                cloned[j][i] = DECIMAL_MAP[recipCode];

                const projected = calculateAhpFromMatrix(cloned);
                if (!projected || projected.cr === null || projected.cr >= calc.cr) {
                    continue;
                }

                const rowCrit = criteria[i];
                const colCrit = criteria[j];
                const currentCode = (codeMatrix && codeMatrix[i] && codeMatrix[i][j]) || String(currentVal);

                candidates.push({
                    rowId: rowCrit.id,
                    rowCode: rowCrit.code,
                    rowName: rowCrit.name,
                    colId: colCrit.id,
                    colCode: colCrit.code,
                    colName: colCrit.name,
                    currentCode,
                    suggestedCode: bestCode,
                    idealRatio,
                    deviationFactor,
                    projectedCR: projected.cr,
                    projectedIsConsistent: Boolean(projected.isConsistent),
                    explanation: "Pair (" + rowCrit.code + " vs " + colCrit.code + ") deviates " +
                        deviationFactor.toFixed(2) + "× from implied priority ratio (~" + idealRatio.toFixed(2) +
                        "). Changing " + currentCode + " → " + bestCode + " lowers CR from " +
                        calc.cr.toFixed(4) + " to " + projected.cr.toFixed(4) + "."
                });
            }
        }

        candidates.sort(function (a, b) {
            if (a.projectedCR !== b.projectedCR) {
                return a.projectedCR - b.projectedCR;
            }
            return b.deviationFactor - a.deviationFactor;
        });

        return candidates.slice(0, 3);
    }

    function initAhpMatrixForm(form, bindTemplateLoader) {
        const selects = Array.from(form.querySelectorAll(".ahp-select"));
        if (!selects.length) return;

        let criteria = [];
        if (form.getAttribute("data-criteria")) {
            try {
                criteria = JSON.parse(form.getAttribute("data-criteria") || "[]");
            } catch (e) {
                criteria = [];
            }
        }

        const totalPairsAttr = Number(form.getAttribute("data-total-pairs") || "0");
        const totalPairs = totalPairsAttr > 0 ? totalPairsAttr : selects.length;
        const canEdit = form.getAttribute("data-can-edit") !== "false";

        const unsavedBadge = form.querySelector(".js-ahp-unsaved");
        const liveStatusBadge = form.querySelector(".js-ahp-live-status");
        const livePairsEl = form.querySelector(".js-ahp-pairs");
        const liveLambdaEl = form.querySelector(".js-ahp-lambda");
        const liveCiEl = form.querySelector(".js-ahp-ci");
        const liveRiEl = form.querySelector(".js-ahp-ri");
        const liveCrEl = form.querySelector(".js-ahp-cr");
        const liveWeightsEl = form.querySelector(".js-ahp-weights");
        const repairPanel = form.querySelector(".js-ahp-repair-panel");
        const repairList = form.querySelector(".js-ahp-repair-list");

        const initialValues = new Map();
        selects.forEach(function (sel) {
            const key = sel.getAttribute("data-row-id") + "_" + sel.getAttribute("data-col-id");
            initialValues.set(key, sel.value.trim());
        });

        function checkUnsavedChanges() {
            if (!unsavedBadge) return;
            let dirty = false;
            for (let i = 0; i < selects.length; i++) {
                const sel = selects[i];
                const key = sel.getAttribute("data-row-id") + "_" + sel.getAttribute("data-col-id");
                if (initialValues.get(key) !== sel.value.trim()) {
                    dirty = true;
                    break;
                }
            }
            unsavedBadge.hidden = !dirty;
        }

        function clearCellHighlights() {
            form.querySelectorAll(".ahp-cell-inconsistent").forEach(function (td) {
                td.classList.remove("ahp-cell-inconsistent");
            });
        }

        function highlightInconsistentCells(suggestions) {
            clearCellHighlights();
            suggestions.forEach(function (s) {
                const td = form.querySelector(
                    'td[data-cell-row="' + s.rowId + '"][data-cell-col="' + s.colId + '"]'
                );
                if (td) {
                    td.classList.add("ahp-cell-inconsistent");
                }
            });
        }

        function renderRepairSuggestions(suggestions) {
            if (!repairPanel || !repairList) return;

            if (!suggestions.length) {
                repairPanel.hidden = true;
                repairList.replaceChildren();
                clearCellHighlights();
                return;
            }

            highlightInconsistentCells(suggestions);
            repairList.replaceChildren();

            const fragment = document.createDocumentFragment();
            suggestions.forEach(function (s) {
                const card = document.createElement("div");
                card.className = "ahp-repair-card";

                const info = document.createElement("div");
                info.className = "ahp-repair-card-info";

                const pairDiv = document.createElement("div");
                pairDiv.className = "ahp-repair-pair";
                const rStrong = document.createElement("strong");
                rStrong.textContent = s.rowCode;
                const vsText = document.createTextNode(" vs ");
                const cStrong = document.createElement("strong");
                cStrong.textContent = s.colCode;
                const namesSpan = document.createElement("span");
                namesSpan.className = "ahp-repair-names";
                namesSpan.textContent = " (" + s.rowName + " vs " + s.colName + ")";
                pairDiv.appendChild(rStrong);
                pairDiv.appendChild(vsText);
                pairDiv.appendChild(cStrong);
                pairDiv.appendChild(namesSpan);

                const shiftDiv = document.createElement("div");
                shiftDiv.className = "ahp-repair-shift";

                const currChip = document.createElement("span");
                currChip.className = "ahp-shift-chip";
                currChip.appendChild(document.createTextNode("Current: "));
                const currStrong = document.createElement("strong");
                currStrong.textContent = s.currentCode;
                currChip.appendChild(currStrong);

                const arrowIcon = document.createElement("i");
                arrowIcon.className = "bi bi-arrow-right";

                const sugChip = document.createElement("span");
                sugChip.className = "ahp-shift-chip ahp-shift-target";
                sugChip.appendChild(document.createTextNode("Suggested: "));
                const sugStrong = document.createElement("strong");
                sugStrong.textContent = s.suggestedCode;
                sugChip.appendChild(sugStrong);

                const projSpan = document.createElement("span");
                projSpan.className = "ahp-projected-cr" + (s.projectedIsConsistent ? " is-consistent" : "");
                projSpan.textContent = "Projected CR: " + s.projectedCR.toFixed(4) +
                    (s.projectedIsConsistent ? " (Consistent ✓)" : "");

                shiftDiv.appendChild(currChip);
                shiftDiv.appendChild(arrowIcon);
                shiftDiv.appendChild(sugChip);
                shiftDiv.appendChild(projSpan);

                const expP = document.createElement("p");
                expP.className = "ahp-repair-explanation";
                expP.textContent = s.explanation;

                info.appendChild(pairDiv);
                info.appendChild(shiftDiv);
                info.appendChild(expP);

                card.appendChild(info);
                if (canEdit) {
                    const applyBtn = document.createElement("button");
                    applyBtn.type = "button";
                    applyBtn.className = "btn-outline ahp-apply-suggestion-btn";
                    applyBtn.setAttribute("data-apply-row", String(s.rowId));
                    applyBtn.setAttribute("data-apply-col", String(s.colId));
                    applyBtn.setAttribute("data-apply-code", s.suggestedCode);
                    const btnIcon = document.createElement("i");
                    btnIcon.className = "bi bi-magic";
                    const btnSpan = document.createElement("span");
                    btnSpan.textContent = "Apply suggestion";
                    applyBtn.appendChild(btnIcon);
                    applyBtn.appendChild(btnSpan);
                    card.appendChild(applyBtn);
                }
                fragment.appendChild(card);
            });

            repairList.appendChild(fragment);
            repairPanel.hidden = false;
        }

        function updateLiveDiagnostics() {
            if (!liveStatusBadge || !criteria.length) return;

            let completedPairs = 0;
            const valueMap = new Map();
            const codeMap = new Map();
            selects.forEach(function (sel) {
                const code = sel.value.trim();
                const parsed = parseScaleValue(code);
                const r = sel.getAttribute("data-row-id");
                const c = sel.getAttribute("data-col-id");
                if (parsed) {
                    completedPairs++;
                    valueMap.set(r + "_" + c, parsed);
                    codeMap.set(r + "_" + c, code);
                }
            });

            if (livePairsEl) {
                livePairsEl.textContent = completedPairs + " / " + totalPairs;
            }

            if (completedPairs < totalPairs || totalPairs === 0) {
                liveStatusBadge.className = "ahp-live-badge ahp-live-incomplete";
                liveStatusBadge.textContent = "Incomplete (" + (totalPairs - completedPairs) + " remaining)";
                if (liveLambdaEl) liveLambdaEl.textContent = "—";
                if (liveCiEl) liveCiEl.textContent = "—";
                if (liveRiEl) liveRiEl.textContent = "—";
                if (liveCrEl) liveCrEl.textContent = "—";
                if (liveWeightsEl) liveWeightsEl.replaceChildren();
                renderRepairSuggestions([]);
                return;
            }

            const n = criteria.length;
            const matrix = Array.from({ length: n }, () => new Array(n).fill(1.0));
            const codeMatrix = Array.from({ length: n }, () => new Array(n).fill("1"));

            for (let i = 0; i < n; i++) {
                for (let j = i + 1; j < n; j++) {
                    const rowId = String(criteria[i].id);
                    const colId = String(criteria[j].id);
                    const val = valueMap.get(rowId + "_" + colId);
                    const code = codeMap.get(rowId + "_" + colId);
                    if (!val) return;
                    const recipCode = formatReciprocalCode(code);
                    matrix[i][j] = val;
                    matrix[j][i] = 1.0 / val;
                    codeMatrix[i][j] = code;
                    codeMatrix[j][i] = recipCode;
                }
            }

            const calc = calculateAhpFromMatrix(matrix);
            if (!calc) return;

            if (liveLambdaEl) liveLambdaEl.textContent = calc.lambdaMax.toFixed(4);
            if (liveCiEl) liveCiEl.textContent = calc.ci.toFixed(4);
            if (liveRiEl) liveRiEl.textContent = calc.ri !== null ? calc.ri.toFixed(4) : "N/A";
            if (liveCrEl) liveCrEl.textContent = calc.cr !== null ? calc.cr.toFixed(4) : "N/A";

            if (calc.isConsistent === true) {
                liveStatusBadge.className = "ahp-live-badge ahp-live-consistent";
                liveStatusBadge.textContent = "✓ Consistent (CR ≤ 0.10)";
                renderRepairSuggestions([]);
            } else if (calc.isConsistent === false) {
                liveStatusBadge.className = "ahp-live-badge ahp-live-inconsistent";
                liveStatusBadge.textContent = "⚠ Inconsistent (CR > 0.10)";
                const suggestions = analyzeInconsistencies(matrix, calc, criteria, codeMatrix);
                renderRepairSuggestions(suggestions);
            } else {
                liveStatusBadge.className = "ahp-live-badge ahp-live-incomplete";
                liveStatusBadge.textContent = "Weights preview (n > 15)";
                renderRepairSuggestions([]);
            }

            if (liveWeightsEl) {
                liveWeightsEl.replaceChildren();
                const frag = document.createDocumentFragment();
                const paired = criteria.map(function (c, idx) {
                    return { code: c.code, name: c.name, weight: calc.weights[idx] };
                }).sort(function (a, b) {
                    return b.weight - a.weight;
                });

                paired.forEach(function (item) {
                    const chip = document.createElement("div");
                    chip.className = "ahp-live-weight-chip";
                    const codeEl = document.createElement("strong");
                    codeEl.textContent = item.code;
                    const pctEl = document.createElement("span");
                    pctEl.textContent = (item.weight * 100).toFixed(1) + "%";
                    chip.title = item.name + ": " + (item.weight * 100).toFixed(2) + "%";
                    chip.appendChild(codeEl);
                    chip.appendChild(pctEl);
                    frag.appendChild(chip);
                });
                liveWeightsEl.appendChild(frag);
            }
        }

        function handleSelectChange(select, highlightPulse) {
            const row = select.getAttribute("data-row-id");
            const col = select.getAttribute("data-col-id");
            const rowName = select.getAttribute("data-row-name") || "Criterion A";
            const colName = select.getAttribute("data-col-name") || "Criterion B";
            const selectedCode = select.value.trim();

            const expEl = form.querySelector('[data-explanation-row="' + row + '"][data-explanation-col="' + col + '"]');
            if (expEl) {
                expEl.textContent = getComparisonExplanation(rowName, colName, selectedCode);
            }

            const hiddenInput = form.querySelector('.ahp-hidden-decimal[data-row-id="' + row + '"][data-col-id="' + col + '"]');
            if (hiddenInput) {
                const numericVal = parseScaleValue(selectedCode);
                hiddenInput.value = numericVal ? numericVal.toFixed(4) : "";
            }

            const invCell = form.querySelector('[data-source-row="' + row + '"][data-source-col="' + col + '"]');
            if (invCell) {
                const parsed = parseScaleValue(selectedCode);
                if (parsed) {
                    const reciprocalCode = formatReciprocalCode(selectedCode);
                    invCell.textContent = reciprocalCode;
                    invCell.className = "ahp-inverse-value";
                    invCell.setAttribute("aria-label", "Reciprocal value: " + reciprocalCode);
                    if (highlightPulse) {
                        invCell.style.transition = "background-color 0.25s ease, color 0.25s ease";
                        invCell.style.background = "var(--lavender-soft, #ede9fe)";
                        invCell.style.color = "var(--lavender-dark, #5b21b6)";
                        setTimeout(function () {
                            invCell.style.background = "";
                            invCell.style.color = "";
                        }, 500);
                    }
                } else {
                    invCell.textContent = "—";
                    invCell.className = "ahp-empty";
                    invCell.setAttribute("aria-label", "No reciprocal value yet");
                }
            }
        }

        selects.forEach(function (select) {
            select.addEventListener("change", function () {
                handleSelectChange(select, true);
                checkUnsavedChanges();
                updateLiveDiagnostics();
            });
        });

        form.addEventListener("click", function (event) {
            const btn = event.target.closest(".ahp-apply-suggestion-btn");
            if (!btn) return;

            const rowId = btn.getAttribute("data-apply-row");
            const colId = btn.getAttribute("data-apply-col");
            const targetCode = btn.getAttribute("data-apply-code");
            if (!rowId || !colId || !targetCode) return;

            const select = form.querySelector(
                '.ahp-select[data-row-id="' + rowId + '"][data-col-id="' + colId + '"]'
            );
            if (!select) return;

            select.value = targetCode;
            select.dispatchEvent(new Event("change", { bubbles: true }));
            select.focus();
        });

        if (bindTemplateLoader) {
            const templateSelect = document.getElementById("ahpTemplateSelect");
            const loadTemplateBtn = document.getElementById("ahpLoadTemplateBtn");
            const templateStatusEl = document.getElementById("ahpTemplateStatus");

            if (loadTemplateBtn && templateSelect) {
                loadTemplateBtn.addEventListener("click", async function () {
                    const sourceId = templateSelect.value;
                    if (!sourceId) {
                        if (templateStatusEl) {
                            templateStatusEl.textContent = "Please choose a template batch first.";
                        }
                        return;
                    }

                    const baseUrl = loadTemplateBtn.getAttribute("data-template-base-url") || "";
                    loadTemplateBtn.disabled = true;
                    if (templateStatusEl) {
                        templateStatusEl.textContent = "Loading template pairwise values...";
                    }

                    try {
                        const response = await fetch(baseUrl + encodeURIComponent(sourceId), {
                            headers: { "Accept": "application/json" }
                        });
                        const payload = await response.json();

                        if (!response.ok) {
                            if (templateStatusEl) {
                                templateStatusEl.textContent = payload.message || "Unable to load template.";
                            }
                            return;
                        }

                        const pairs = payload.pairs || {};
                        let applied = 0;

                        selects.forEach(function (sel) {
                            const key = sel.getAttribute("data-row-id") + "_" + sel.getAttribute("data-col-id");
                            if (Object.prototype.hasOwnProperty.call(pairs, key) && RECIPROCAL_MAP[pairs[key]]) {
                                sel.value = pairs[key];
                                handleSelectChange(sel, false);
                                applied++;
                            }
                        });

                        checkUnsavedChanges();
                        updateLiveDiagnostics();

                        if (templateStatusEl) {
                            templateStatusEl.textContent =
                                "Applied " + applied + " of " + totalPairs + " pairs from " +
                                (payload.sourceBatchCode || "template") + ". Review and save changes.";
                        }
                    } catch (err) {
                        if (templateStatusEl) {
                            templateStatusEl.textContent = "Error loading template matrix. Please try again.";
                        }
                    } finally {
                        loadTemplateBtn.disabled = false;
                    }
                });
            }
        }

        updateLiveDiagnostics();
        checkUnsavedChanges();
    }

    function initNativeDialogs() {
        document.querySelectorAll("dialog.dss-native-dialog").forEach(function (dialog) {
            dialog.addEventListener("close", function () {
                dialog.returnValue = "";
            });
        });

        const hasInvokerCommands = typeof HTMLButtonElement !== "undefined" &&
            ("commandForElement" in HTMLButtonElement.prototype);

        if (!hasInvokerCommands) {
            document.addEventListener("click", function (event) {
                const openBtn = event.target.closest("[data-open-dialog]");
                if (openBtn) {
                    const targetId = openBtn.getAttribute("data-open-dialog");
                    const dlg = targetId ? document.getElementById(targetId) : null;
                    if (dlg && typeof dlg.showModal === "function" && !dlg.open) {
                        dlg.showModal();
                    }
                    return;
                }

                const closeBtn = event.target.closest("[data-close-dialog]");
                if (closeBtn) {
                    const targetId = closeBtn.getAttribute("data-close-dialog");
                    const dlg = targetId ? document.getElementById(targetId) : null;
                    if (dlg && typeof dlg.close === "function" && dlg.open) {
                        dlg.close("cancel");
                    }
                }
            });
        }
    }

    function initTabs() {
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
                    if (event.key === "ArrowRight") {
                        nextIdx = (index + 1) % tabs.length;
                    } else if (event.key === "ArrowLeft") {
                        nextIdx = (index - 1 + tabs.length) % tabs.length;
                    } else if (event.key === "Home") {
                        nextIdx = 0;
                    } else if (event.key === "End") {
                        nextIdx = tabs.length - 1;
                    }
                    if (nextIdx >= 0) {
                        event.preventDefault();
                        activateTab(tabs[nextIdx], true);
                    }
                });
            });

            panels.forEach(function (panel) {
                panel.addEventListener("beforematch", function () {
                    const matchingTab = tabs.find(t => t.getAttribute("data-tab-target") === panel.id);
                    if (matchingTab) {
                        activateTab(matchingTab, false);
                    }
                });
            });
        });
    }

    function initAiElicitationCopilot() {
        const aiForm = document.getElementById("ahpAiSuggestForm");
        if (!aiForm) return;

        const promptInput = document.getElementById("ahpAiPromptInput");
        const submitBtn = document.getElementById("ahpAiSuggestBtn");
        const progressEl = document.getElementById("ahpAiProgress");
        const statusEl = document.getElementById("ahpAiStatus");
        const resultEl = document.getElementById("ahpAiResult");
        const providerBadge = document.getElementById("ahpAiProviderBadge");
        const crBadge = document.getElementById("ahpAiCrBadge");
        const rationaleEl = document.getElementById("ahpAiRationale");
        const weightsEl = document.getElementById("ahpAiWeights");
        const applyBtn = document.getElementById("ahpAiApplyBtn");

        let latestDraft = null;

        if (promptInput) {
            promptInput.addEventListener("keydown", function (event) {
                if (event.key === "Enter" && event.isComposing) {
                    event.preventDefault();
                }
            });
        }

        aiForm.addEventListener("submit", async function (event) {
            event.preventDefault();
            if (!submitBtn) return;

            submitBtn.disabled = true;
            if (progressEl) progressEl.hidden = false;
            if (statusEl) statusEl.textContent = "Generating consistent AHP priority draft...";

            try {
                const body = new FormData(aiForm);
                const response = await fetch(aiForm.action, {
                    method: "POST",
                    body: body,
                    headers: { "Accept": "application/json" }
                });
                const payload = await response.json();

                if (!response.ok) {
                    if (statusEl) {
                        statusEl.textContent = (payload && payload.message) ? payload.message : "Unable to generate AI AHP draft.";
                    }
                    if (resultEl) resultEl.hidden = true;
                    return;
                }

                latestDraft = payload;
                if (providerBadge) {
                    providerBadge.className = "ahp-live-badge ahp-live-consistent";
                    providerBadge.textContent = payload.providerLabel || "AI Priority Coach";
                }
                if (crBadge) {
                    const crVal = typeof payload.projectedCR === "number" ? payload.projectedCR.toFixed(4) : "0.0000";
                    crBadge.textContent = "Projected CR: " + crVal + (payload.wasRepairedForConsistency ? " (Projected Consistent)" : "");
                    crBadge.className = "ahp-cr-pill " + (payload.projectedIsConsistent ? "is-ok" : "is-warn");
                }
                if (rationaleEl) {
                    rationaleEl.textContent = payload.overallRationale || "";
                }
                if (weightsEl) {
                    weightsEl.replaceChildren();
                    const frag = document.createDocumentFragment();
                    (payload.projectedWeights || []).forEach(function (w) {
                        const chip = document.createElement("div");
                        chip.className = "ahp-live-weight-chip";
                        const codeEl = document.createElement("strong");
                        codeEl.textContent = w.criteriaCode || "";
                        const pctEl = document.createElement("span");
                        pctEl.textContent = ((Number(w.weightValue) || 0) * 100).toFixed(1) + "%";
                        chip.title = (w.criteriaName || w.criteriaCode || "") + ": " + pctEl.textContent;
                        chip.appendChild(codeEl);
                        chip.appendChild(pctEl);
                        frag.appendChild(chip);
                    });
                    weightsEl.appendChild(frag);
                }

                if (applyBtn) {
                    applyBtn.disabled = !(payload.pairs && payload.pairs.length > 0);
                }
                if (resultEl) resultEl.hidden = false;
                if (statusEl) {
                    statusEl.textContent = "AI draft ready (" + (payload.pairs ? payload.pairs.length : 0) + " pairwise values). Click Apply Draft to preview in your matrix.";
                }
            } catch (err) {
                if (statusEl) {
                    statusEl.textContent = "Error communicating with AI AHP elicitation endpoint.";
                }
            } finally {
                submitBtn.disabled = false;
                if (progressEl) progressEl.hidden = true;
            }
        });

        if (applyBtn) {
            applyBtn.addEventListener("click", function () {
                if (!latestDraft || !Array.isArray(latestDraft.pairs)) return;

                const targetFormId = aiForm.getAttribute("data-ai-target-form") || "ahpForm";
                const targetForm = document.getElementById(targetFormId) ||
                    document.querySelector('form[data-ahp-matrix-form="true"]');
                if (!targetForm) return;

                const parentPanel = targetForm.closest('[role="tabpanel"]');
                if (parentPanel && parentPanel.hasAttribute("hidden")) {
                    const tabBtn = document.querySelector('[data-tab-target="' + parentPanel.id + '"]');
                    if (tabBtn) tabBtn.click();
                }

                let appliedCount = 0;
                latestDraft.pairs.forEach(function (pair) {
                    const sel = targetForm.querySelector(
                        '.ahp-select[data-row-id="' + pair.criteriaRowId + '"][data-col-id="' + pair.criteriaColId + '"]'
                    );
                    if (sel && RECIPROCAL_MAP[pair.scaleCode]) {
                        sel.value = pair.scaleCode;
                        sel.dispatchEvent(new Event("change", { bubbles: true }));
                        appliedCount++;
                    }
                });

                if (statusEl) {
                    statusEl.textContent = "Applied " + appliedCount + " drafted comparison(s) into the matrix. Review and save or submit when ready.";
                }
            });
        }
    }

    document.addEventListener("DOMContentLoaded", function () {
        initNativeDialogs();
        initTabs();
        initAiElicitationCopilot();

        document.querySelectorAll('form[data-ahp-matrix-form="true"]').forEach(function (form) {
            const isMainForm = form.id === "ahpForm";
            initAhpMatrixForm(form, isMainForm);
        });
    });
})();
