(function () {
    "use strict";

    function initSupplierScorecardChart() {
        const canvas = document.getElementById("supplierTrendChart");
        const payloadEl = document.getElementById("supplierTrendPayload");
        if (!canvas || !payloadEl || typeof Chart === "undefined") {
            return;
        }

        let points = [];
        try {
            points = JSON.parse(payloadEl.textContent || "[]");
        } catch {
            return;
        }

        if (!Array.isArray(points) || points.length === 0) {
            return;
        }

        const labels = points.map((p) => p.BatchCode || ("#" + p.BatchId));
        const values = points.map((p) => Number(p.ClosenessCoefficient || 0));
        const pointColors = points.map((p) => (p.IsWinner ? "#15803d" : "#b8502e"));
        const pointRadii = points.map((p) => (p.IsWinner ? 6 : 4.5));

        const ctx = canvas.getContext("2d");
        if (!ctx) {
            return;
        }

        new Chart(ctx, {
            type: "line",
            data: {
                labels: labels,
                datasets: [
                    {
                        label: "TOPSIS Closeness Coefficient (CC)",
                        data: values,
                        borderColor: "#b8502e",
                        backgroundColor: "rgba(184, 80, 46, 0.12)",
                        borderWidth: 2.5,
                        fill: true,
                        tension: 0.25,
                        pointBackgroundColor: pointColors,
                        pointBorderColor: "#ffffff",
                        pointBorderWidth: 2,
                        pointRadius: pointRadii,
                        pointHoverRadius: 7
                    }
                ]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                interaction: {
                    mode: "index",
                    intersect: false
                },
                plugins: {
                    legend: {
                        display: false
                    },
                    tooltip: {
                        backgroundColor: "#1e293b",
                        padding: 10,
                        cornerRadius: 8,
                        callbacks: {
                            title: function (items) {
                                if (!items || items.length === 0) return "";
                                const idx = items[0].dataIndex;
                                const p = points[idx];
                                return `${p.BatchCode} — ${p.BatchName}`;
                            },
                            label: function (context) {
                                const p = points[context.dataIndex];
                                const winnerTag = p.IsWinner ? " · Selected Winner" : "";
                                return [
                                    `CC: ${Number(p.ClosenessCoefficient).toFixed(4)}`,
                                    `Rank: #${p.RankNo} / ${p.TotalCompetitors}${winnerTag}`
                                ];
                            }
                        }
                    }
                },
                scales: {
                    y: {
                        min: 0,
                        max: 1,
                        ticks: {
                            stepSize: 0.2,
                            color: "#64748b",
                            font: {
                                size: 11
                            }
                        },
                        grid: {
                            color: "rgba(148, 163, 184, 0.18)"
                        }
                    },
                    x: {
                        ticks: {
                            color: "#475569",
                            font: {
                                size: 11,
                                weight: "600"
                            }
                        },
                        grid: {
                            display: false
                        }
                    }
                }
            }
        });
    }

    document.addEventListener("DOMContentLoaded", initSupplierScorecardChart);
})();
