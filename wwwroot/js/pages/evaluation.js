/**
 * Evaluation Matrix Interactions:
 * 1. Real-time completion progress tracker
 * 2. Blur-based validation + live statistical outlier reminder detection (Median/MAD + 5x heuristic)
 * 3. Multi-cell Excel / Google Sheets clipboard TSV paste into grid
 * 4. Native modal Excel/CSV import preview & apply-to-grid workflow
 */
(function () {
    "use strict";

    function computeMedian(sorted) {
        if (!sorted.length) return 0;
        const mid = Math.floor(sorted.length / 2);
        return sorted.length % 2 === 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    document.addEventListener("DOMContentLoaded", function () {
        const inputs = Array.from(document.querySelectorAll(".score-input"));
        const totalInputs = inputs.length;
        const progressText = document.getElementById("progressText");
        const progressBar = document.getElementById("progressBar");
        const progressStatus = document.getElementById("progressStatus");
        const summaryCompletion = document.getElementById("summaryCompletion");
        const pasteStatusEl = document.getElementById("evalPasteStatus");

        const inputByGrid = new Map();
        const inputByIds = new Map();
        const inputsByColId = new Map();

        inputs.forEach(function (inp) {
            const r = inp.getAttribute("data-row-idx");
            const c = inp.getAttribute("data-col-idx");
            const sId = inp.getAttribute("data-supplier-id");
            const cId = inp.getAttribute("data-criteria-id");
            inputByGrid.set(r + "_" + c, inp);
            inputByIds.set(sId + "_" + cId, inp);
            if (!inputsByColId.has(cId)) {
                inputsByColId.set(cId, []);
            }
            inputsByColId.get(cId).push(inp);
        });

        function updateProgress() {
            let filled = 0;
            inputs.forEach(function (inp) {
                if (inp.value && inp.value.trim() !== "") {
                    filled++;
                }
            });

            if (progressText) {
                progressText.textContent = filled + " / " + totalInputs + " values entered";
            }
            if (summaryCompletion) {
                summaryCompletion.textContent = filled + " / " + totalInputs;
            }
            if (progressBar && totalInputs > 0) {
                const pct = Math.min(100, (filled * 100 / totalInputs));
                progressBar.style.width = pct + "%";
            }
            if (progressStatus) {
                if (filled >= totalInputs && totalInputs > 0) {
                    progressStatus.textContent = "Complete";
                    progressStatus.className = "evaluation-progress-complete";
                } else {
                    progressStatus.textContent = "In progress";
                    progressStatus.className = "evaluation-progress-pending";
                }
            }
        }

        function validateInputValue(inp) {
            const raw = inp.value.trim();
            if (raw === "") {
                inp.removeAttribute("aria-invalid");
                inp.setCustomValidity("");
                inp.classList.remove("is-invalid");
                return true;
            }

            const num = Number(raw);
            if (!Number.isFinite(num)) {
                inp.setAttribute("aria-invalid", "true");
                inp.setCustomValidity("Enter a valid numeric score.");
                inp.classList.add("is-invalid");
                return false;
            }

            const isRating = inp.getAttribute("data-is-rating") === "true";
            if (isRating && (num < 0 || num > 10)) {
                inp.setAttribute("aria-invalid", "true");
                inp.setCustomValidity("Rating score must be between 0 and 10.");
                inp.classList.add("is-invalid");
                return false;
            }

            if (!isRating && num < 0) {
                inp.setAttribute("aria-invalid", "true");
                inp.setCustomValidity("Score cannot be negative.");
                inp.classList.add("is-invalid");
                return false;
            }

            inp.removeAttribute("aria-invalid");
            inp.setCustomValidity("");
            inp.classList.remove("is-invalid");
            return true;
        }

        function refreshColumnOutliers(criteriaId) {
            const colInputs = inputsByColId.get(String(criteriaId)) || [];
            if (!colInputs.length) return;
            const isRating = colInputs[0].getAttribute("data-is-rating") === "true";

            colInputs.forEach(function (inp) {
                const td = inp.closest("td.score-cell");
                if (!td) return;
                td.classList.remove("has-outlier");
                const hintEl = td.querySelector(".js-cell-outlier-hint");
                if (hintEl) {
                    hintEl.hidden = true;
                    hintEl.textContent = "";
                }
            });

            if (isRating || colInputs.length < 3) return;

            const validEntries = [];
            const positiveVals = [];
            colInputs.forEach(function (inp) {
                const raw = inp.value.trim();
                if (raw === "") return;
                const val = Number(raw);
                if (!Number.isFinite(val) || val < 0) return;
                validEntries.push({ inp, val });
                if (val > 0) positiveVals.push(val);
            });

            if (validEntries.length < 3 || positiveVals.length < 3) return;

            positiveVals.sort((a, b) => a - b);
            const median = computeMedian(positiveVals);
            if (median <= 0) return;

            const devs = positiveVals.map(v => Math.abs(v - median)).sort((a, b) => a - b);
            const mad = computeMedian(devs);

            validEntries.forEach(function (entry) {
                let message = "";
                if (entry.val === 0) {
                    message = "Zero entered while median is " + median.toFixed(2) + " — verify zero.";
                } else {
                    const ratio = entry.val >= median ? entry.val / median : median / entry.val;
                    if (ratio >= 5.0) {
                        const dir = entry.val >= median ? "higher" : "lower";
                        message = ratio.toFixed(1) + "× " + dir + " than median (" + median.toFixed(2) + ").";
                    } else if (mad > 0) {
                        const z = Math.abs(0.6745 * (entry.val - median) / mad);
                        if (z > 3.5) {
                            message = "Outlier (Z = " + z.toFixed(1) + " vs median " + median.toFixed(2) + ").";
                        }
                    }
                }

                if (message) {
                    const td = entry.inp.closest("td.score-cell");
                    if (td) {
                        td.classList.add("has-outlier");
                        const hintEl = td.querySelector(".js-cell-outlier-hint");
                        if (hintEl) {
                            hintEl.textContent = message;
                            hintEl.hidden = false;
                        }
                    }
                }
            });
        }

        function refreshAllColumnOutliers() {
            inputsByColId.forEach(function (_, criteriaId) {
                refreshColumnOutliers(criteriaId);
            });
        }

        inputs.forEach(function (inp) {
            let dirty = false;

            inp.addEventListener("input", function () {
                dirty = true;
                // Clear error styling while typing, per forms guidance
                inp.removeAttribute("aria-invalid");
                inp.setCustomValidity("");
                inp.classList.remove("is-invalid");
                updateProgress();
            });

            inp.addEventListener("blur", function () {
                if (!dirty) return;
                validateInputValue(inp);
                refreshColumnOutliers(inp.getAttribute("data-criteria-id"));
            });

            inp.addEventListener("paste", function (event) {
                const clip = event.clipboardData || window.clipboardData;
                if (!clip) return;
                const rawText = clip.getData("text");
                if (!rawText) return;

                // Single scalar paste: let browser handle natively, then refresh on input/blur
                const hasTabs = rawText.indexOf("\t") >= 0;
                const hasLines = rawText.trim().indexOf("\n") >= 0;
                if (!hasTabs && !hasLines) {
                    return;
                }

                event.preventDefault();
                const startRow = Number(inp.getAttribute("data-row-idx"));
                const startCol = Number(inp.getAttribute("data-col-idx"));

                const lines = rawText
                    .replace(/\r\n/g, "\n")
                    .replace(/\r/g, "\n")
                    .split("\n")
                    .filter(l => l.trim().length > 0);

                let rows = lines.map(l => l.split("\t"));

                // Skip optional pasted header row if row 0 is mostly non-numeric strings
                if (rows.length > 1) {
                    const firstRowNonNumeric = rows[0].filter(cell => cell.trim() !== "" && !Number.isFinite(Number(cell.trim()))).length;
                    if (firstRowNonNumeric > rows[0].length / 2) {
                        rows = rows.slice(1);
                    }
                }

                let applied = 0;
                let invalidSkipped = 0;

                for (let rOff = 0; rOff < rows.length; rOff++) {
                    let rowCells = rows[rOff];
                    // If pasted block includes leading Supplier Code column
                    if (startCol === 0 && rowCells.length > 1 && rowCells[0].trim() !== "" && !Number.isFinite(Number(rowCells[0].trim()))) {
                        rowCells = rowCells.slice(1);
                    }

                    for (let cOff = 0; cOff < rowCells.length; cOff++) {
                        const target = inputByGrid.get((startRow + rOff) + "_" + (startCol + cOff));
                        if (!target) continue;

                        const cellText = rowCells[cOff].trim();
                        if (cellText === "") continue;

                        const parsed = Number(cellText.replace(/,/g, ""));
                        if (!Number.isFinite(parsed)) {
                            invalidSkipped++;
                            continue;
                        }

                        target.value = String(parsed);
                        validateInputValue(target);
                        applied++;
                    }
                }

                updateProgress();
                refreshAllColumnOutliers();

                if (pasteStatusEl) {
                    pasteStatusEl.textContent = "Pasted " + applied + " cell(s) from clipboard" +
                        (invalidSkipped > 0 ? " (" + invalidSkipped + " non-numeric skipped)." : ". Review and click 'Save evaluation' to persist.");
                }
            });
        });

        // Native Dialog Helpers + Light-Dismiss & Invoker Fallbacks (handles Import & AI RFQ Dialogs)
        const importDialog = document.getElementById("evalImportDialog");
        const hasInvokerCommands = typeof HTMLButtonElement !== "undefined" &&
            ("commandForElement" in HTMLButtonElement.prototype);

        document.querySelectorAll("dialog.dss-native-dialog").forEach(function (dlg) {
            dlg.addEventListener("close", function () {
                dlg.returnValue = "";
            });

            if (!("closedBy" in HTMLDialogElement.prototype)) {
                let pressedOutside = false;
                const outside = function (e) {
                    const r = dlg.getBoundingClientRect();
                    return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
                };
                dlg.addEventListener("pointerdown", function (e) { pressedOutside = outside(e); });
                dlg.addEventListener("pointerup", function (e) { if (pressedOutside && outside(e)) dlg.close(); });
            }
        });

        if (!hasInvokerCommands) {
            document.addEventListener("click", function (event) {
                const openBtn = event.target.closest("[data-open-dialog]");
                if (openBtn) {
                    const id = openBtn.getAttribute("data-open-dialog");
                    const dlg = id ? document.getElementById(id) : null;
                    if (dlg && typeof dlg.showModal === "function" && !dlg.open) {
                        dlg.showModal();
                    }
                    return;
                }
                const closeBtn = event.target.closest("[data-close-dialog]");
                if (closeBtn) {
                    const id = closeBtn.getAttribute("data-close-dialog");
                    const dlg = id ? document.getElementById(id) : null;
                    if (dlg && typeof dlg.close === "function" && dlg.open) {
                        dlg.close("cancel");
                    }
                }
            });
        }

        const fileInput = document.getElementById("evalImportFileInput");
        const previewBtn = document.getElementById("evalPreviewBtn");
        const applyGridBtn = document.getElementById("evalApplyGridBtn");
        const previewOutput = document.getElementById("evalPreviewOutput");
        const previewSummary = document.getElementById("evalPreviewSummary");
        const previewErrors = document.getElementById("evalPreviewErrors");
        const previewBody = document.getElementById("evalPreviewBody");
        const importForm = document.getElementById("evalImportForm");

        let lastPreviewPayload = null;

        if (previewBtn && fileInput && importForm) {
            previewBtn.addEventListener("click", async function () {
                if (!fileInput.files || !fileInput.files.length) {
                    fileInput.reportValidity();
                    fileInput.focus();
                    return;
                }

                const formData = new FormData();
                formData.append("batchId", importForm.querySelector('input[name="batchId"]').value);
                formData.append("file", fileInput.files[0]);

                const tokenInput = importForm.querySelector('input[name="__RequestVerificationToken"]');
                if (tokenInput) {
                    formData.append("__RequestVerificationToken", tokenInput.value);
                }

                previewBtn.disabled = true;
                if (applyGridBtn) applyGridBtn.disabled = true;

                try {
                    const url = previewBtn.getAttribute("data-preview-url");
                    const response = await fetch(url, {
                        method: "POST",
                        body: formData
                    });
                    const payload = await response.json();

                    if (!response.ok) {
                        if (previewOutput) previewOutput.hidden = false;
                        if (previewSummary) previewSummary.textContent = payload.message || "Preview failed.";
                        if (previewErrors) previewErrors.hidden = true;
                        if (previewBody) previewBody.replaceChildren();
                        lastPreviewPayload = null;
                        return;
                    }

                    lastPreviewPayload = payload;
                    if (previewOutput) previewOutput.hidden = false;

                    if (previewSummary) {
                        previewSummary.textContent =
                            "File '" + payload.fileName + "': " + payload.matchedSupplierCount + " suppliers, " +
                            payload.matchedCriteriaCount + " criteria, " + payload.validCellCount + " valid cell(s) (" +
                            payload.changedCellCount + " changed), " + payload.errorCount + " error(s), " +
                            payload.warningCount + " outlier warning(s).";
                    }

                    if (previewErrors) {
                        const globalErrs = payload.globalErrors || [];
                        if (globalErrs.length) {
                            previewErrors.replaceChildren();
                            globalErrs.forEach(function (err) {
                                const div = document.createElement("div");
                                div.textContent = err;
                                previewErrors.appendChild(div);
                            });
                            previewErrors.hidden = false;
                        } else {
                            previewErrors.hidden = true;
                            previewErrors.replaceChildren();
                        }
                    }

                    if (previewBody) {
                        previewBody.replaceChildren();
                        const frag = document.createDocumentFragment();
                        (payload.cells || []).slice(0, 60).forEach(function (cell) {
                            const tr = document.createElement("tr");

                            const th = document.createElement("th");
                            th.scope = "row";
                            th.textContent = cell.supplierCode;

                            const tdCrit = document.createElement("td");
                            tdCrit.textContent = cell.criteriaCode;

                            const tdPrev = document.createElement("td");
                            tdPrev.textContent = cell.existingValue !== null && cell.existingValue !== undefined
                                ? String(cell.existingValue) : "—";

                            const tdNew = document.createElement("td");
                            tdNew.textContent = cell.isValid ? String(cell.parsedValue) : cell.rawText;

                            const tdStatus = document.createElement("td");
                            tdStatus.textContent = !cell.isValid
                                ? ("Error: " + (cell.errorMessage || "Invalid"))
                                : (cell.isChanged ? "Updated" : "Unchanged");
                            if (!cell.isValid) tdStatus.className = "text-danger";

                            tr.appendChild(th);
                            tr.appendChild(tdCrit);
                            tr.appendChild(tdPrev);
                            tr.appendChild(tdNew);
                            tr.appendChild(tdStatus);
                            frag.appendChild(tr);
                        });
                        previewBody.appendChild(frag);
                    }

                    if (applyGridBtn) {
                        applyGridBtn.disabled = !(payload.errorCount === 0 && payload.validCellCount > 0);
                    }
                } catch (err) {
                    if (previewOutput) previewOutput.hidden = false;
                    if (previewSummary) previewSummary.textContent = "Unable to preview import file.";
                } finally {
                    previewBtn.disabled = false;
                }
            });
        }

        if (applyGridBtn) {
            applyGridBtn.addEventListener("click", function () {
                if (!lastPreviewPayload || !lastPreviewPayload.cells) return;

                let applied = 0;
                lastPreviewPayload.cells.forEach(function (cell) {
                    if (!cell.isValid || cell.parsedValue === null || cell.parsedValue === undefined) return;
                    const inp = inputByIds.get(cell.supplierId + "_" + cell.criteriaId);
                    if (inp) {
                        inp.value = String(cell.parsedValue);
                        validateInputValue(inp);
                        applied++;
                    }
                });

                updateProgress();
                refreshAllColumnOutliers();

                if (pasteStatusEl) {
                    pasteStatusEl.textContent = "Applied " + applied + " imported score(s) into the grid. Click 'Save evaluation' to persist.";
                }
                if (importDialog && importDialog.open) {
                    importDialog.close("applied");
                }
            });
        }

        // AI RFQ Document-to-Score Extraction Copilot
        const aiDialog = document.getElementById("evalAiExtractDialog");
        const aiForm = document.getElementById("evalAiExtractForm");
        const aiFilesInput = document.getElementById("evalAiFilesInput");
        const aiRawText = document.getElementById("evalAiRawText");
        const aiAnalyzeBtn = document.getElementById("evalAiAnalyzeBtn");
        const aiApplyBtn = document.getElementById("evalAiApplyBtn");
        const aiProgress = document.getElementById("evalAiProgress");
        const aiStatus = document.getElementById("evalAiStatus");
        const aiWarnings = document.getElementById("evalAiWarnings");
        const aiResultsWrap = document.getElementById("evalAiResultsWrap");
        const aiResultsBody = document.getElementById("evalAiResultsBody");
        const aiSelectAllChk = document.getElementById("evalAiSelectAllChk");
        const aiProviderMeta = document.getElementById("evalAiProviderMeta");
        let lastAiExtraction = null;

        if (aiRawText && aiAnalyzeBtn) {
            aiRawText.addEventListener("keydown", function (e) {
                if (e.isComposing) return;
                if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
                    e.preventDefault();
                    aiAnalyzeBtn.click();
                }
            });
        }

        if (aiSelectAllChk && aiResultsBody) {
            aiSelectAllChk.addEventListener("change", function () {
                aiResultsBody.querySelectorAll('input[type="checkbox"]').forEach(function (chk) {
                    chk.checked = aiSelectAllChk.checked;
                });
            });
        }

        if (aiAnalyzeBtn && aiForm) {
            aiAnalyzeBtn.addEventListener("click", async function () {
                const hasFiles = aiFilesInput && aiFilesInput.files && aiFilesInput.files.length > 0;
                const rawTxt = aiRawText ? aiRawText.value.trim() : "";
                if (!hasFiles && !rawTxt) {
                    if (aiStatus) aiStatus.textContent = "Select one or more RFQ files or paste quote text first.";
                    if (aiRawText) aiRawText.focus();
                    return;
                }

                const formData = new FormData();
                if (hasFiles) {
                    Array.from(aiFilesInput.files).forEach(function (f) {
                        formData.append("files", f);
                    });
                }
                formData.append("rawQuoteText", rawTxt);
                const tokenEl = aiForm.querySelector('input[name="__RequestVerificationToken"]');
                if (tokenEl) {
                    formData.append("__RequestVerificationToken", tokenEl.value);
                }

                aiAnalyzeBtn.disabled = true;
                if (aiApplyBtn) aiApplyBtn.disabled = true;
                if (aiProgress) aiProgress.hidden = false;
                if (aiStatus) aiStatus.textContent = "Parsing RFQ documents and matching supplier criteria...";

                try {
                    const resp = await fetch(aiAnalyzeBtn.getAttribute("data-extract-url"), {
                        method: "POST",
                        body: formData
                    });
                    const payload = await resp.json();
                    if (!resp.ok) {
                        if (aiStatus) aiStatus.textContent = payload.message || "RFQ extraction failed.";
                        return;
                    }

                    lastAiExtraction = payload;
                    const candidates = payload.candidates || [];
                    const warns = payload.warnings || [];

                    if (aiWarnings) {
                        if (warns.length) {
                            aiWarnings.replaceChildren();
                            warns.forEach(function (w) {
                                const div = document.createElement("div");
                                div.textContent = w;
                                aiWarnings.appendChild(div);
                            });
                            aiWarnings.hidden = false;
                        } else {
                            aiWarnings.hidden = true;
                            aiWarnings.replaceChildren();
                        }
                    }

                    if (aiProviderMeta) {
                        aiProviderMeta.textContent = (payload.providerLabel || "Copilot") + " · " + candidates.length + " candidate(s)";
                    }

                    if (aiResultsBody) {
                        aiResultsBody.replaceChildren();
                        const frag = document.createDocumentFragment();
                        candidates.forEach(function (c, idx) {
                            const tr = document.createElement("tr");

                            const tdChk = document.createElement("td");
                            const chk = document.createElement("input");
                            chk.type = "checkbox";
                            chk.checked = true;
                            chk.setAttribute("data-cand-idx", String(idx));
                            chk.setAttribute("aria-label", "Apply " + c.supplierCode + " " + c.criteriaCode);
                            tdChk.appendChild(chk);

                            const thSup = document.createElement("th");
                            thSup.scope = "row";
                            thSup.textContent = c.supplierCode + " · " + c.supplierName;

                            const tdCrit = document.createElement("td");
                            tdCrit.textContent = c.criteriaCode + " (" + c.criteriaName + ")";

                            const tdCurr = document.createElement("td");
                            tdCurr.textContent = c.existingScore !== null && c.existingScore !== undefined ? String(c.existingScore) : "—";

                            const tdProp = document.createElement("td");
                            const strong = document.createElement("strong");
                            strong.textContent = String(c.proposedScore);
                            tdProp.appendChild(strong);

                            const tdCite = document.createElement("td");
                            tdCite.textContent = "[" + c.confidence + "] " + c.sourceFile + ": " + (c.sourceSnippet || "");

                            tr.appendChild(tdChk);
                            tr.appendChild(thSup);
                            tr.appendChild(tdCrit);
                            tr.appendChild(tdCurr);
                            tr.appendChild(tdProp);
                            tr.appendChild(tdCite);
                            frag.appendChild(tr);
                        });
                        aiResultsBody.appendChild(frag);
                    }

                    if (aiResultsWrap) aiResultsWrap.hidden = candidates.length === 0;
                    if (aiApplyBtn) aiApplyBtn.disabled = candidates.length === 0;
                    if (aiSelectAllChk) aiSelectAllChk.checked = true;
                    if (aiStatus) {
                        aiStatus.textContent = candidates.length > 0
                            ? "Review extracted drafts below, uncheck any uncertain rows, then apply to the matrix."
                            : "No matching supplier criterion scores extracted.";
                    }
                } catch {
                    if (aiStatus) aiStatus.textContent = "Error communicating with AI RFQ extraction service.";
                } finally {
                    aiAnalyzeBtn.disabled = false;
                    if (aiProgress) aiProgress.hidden = true;
                }
            });
        }

        if (aiApplyBtn && aiResultsBody) {
            aiApplyBtn.addEventListener("click", function () {
                if (!lastAiExtraction || !lastAiExtraction.candidates) return;

                let applied = 0;
                aiResultsBody.querySelectorAll('input[type="checkbox"]:checked').forEach(function (chk) {
                    const idx = Number(chk.getAttribute("data-cand-idx"));
                    const c = lastAiExtraction.candidates[idx];
                    if (!c) return;
                    const inp = inputByIds.get(c.supplierId + "_" + c.criteriaId);
                    if (inp) {
                        inp.value = String(c.proposedScore);
                        inp.classList.add("is-ai-draft");
                        validateInputValue(inp);
                        applied++;
                    }
                });

                updateProgress();
                refreshAllColumnOutliers();

                if (pasteStatusEl) {
                    pasteStatusEl.textContent = "Applied " + applied + " AI-extracted draft score(s). Review blue-tinted cells and click 'Save evaluation' to persist.";
                }
                if (aiDialog && aiDialog.open) {
                    aiDialog.close("applied");
                }
            });
        }
    });
})();
