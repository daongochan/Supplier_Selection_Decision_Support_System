"""
Independent Mathematical Verification Script for AHP and TOPSIS Algorithms.
Supplier Selection Decision Support System (DSS)

This script computes reference benchmarks using Python (NumPy if available,
or pure-Python power iteration / linear algebra fallback):
1. Exact Principal Eigenvector and Geometric Mean for AHP
2. Standard Vector TOPSIS with Benefit & Cost criteria
3. Invariant properties (scale invariance, permutation invariance)
4. Standard Competition Ranking (1, 2, 2, 4)

Usage:
    python tools/verify/verify_mcdm.py
    uv run --with numpy python tools/verify/verify_mcdm.py
"""

import argparse
import heapq
import json
import math
import sys
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

try:
    import numpy as np
    HAS_NUMPY = True
except ImportError:
    np = None
    HAS_NUMPY = False

# Random Index (RI) table according to Saaty
SAATY_RI = {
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
}


def _to_2d_list(matrix):
    if HAS_NUMPY and isinstance(matrix, np.ndarray):
        return matrix.tolist()
    return [[float(v) for v in row] for row in matrix]


def _to_1d_list(vec):
    if HAS_NUMPY and isinstance(vec, np.ndarray):
        return [float(v) for v in vec.tolist()]
    return [float(v) for v in vec]


def _principal_eigenvector_power_method(matrix_rows: list[list[float]], max_iter: int = 10000, tol: float = 1e-14):
    """
    Computes the Perron-Frobenius principal eigenvector and dominant eigenvalue
    for a positive reciprocal matrix using power iteration.
    """
    n = len(matrix_rows)
    v = [1.0 / n] * n
    for _ in range(max_iter):
        av = [sum(matrix_rows[i][j] * v[j] for j in range(n)) for i in range(n)]
        s = sum(av)
        v_next = [x / s for x in av]
        diff = max(abs(v_next[i] - v[i]) for i in range(n))
        v = v_next
        if diff < tol:
            break
    av = [sum(matrix_rows[i][j] * v[j] for j in range(n)) for i in range(n)]
    lambda_max = sum(av[i] / v[i] for i in range(n)) / n
    return lambda_max, v


def calculate_ahp(matrix):
    """
    Computes AHP using both:
    1. Geometric Mean Method (Row Geometric Mean) - used in C# service
    2. Exact Principal Eigenvector Method (NumPy eig or Power Method)
    """
    rows = _to_2d_list(matrix)
    n = len(rows)
    assert all(len(r) == n for r in rows), "Matrix must be square"

    # --- 1. Row Geometric Mean Method ---
    gm = [math.exp(sum(math.log(rows[i][j]) for j in range(n)) / n) for i in range(n)]
    gm_sum = sum(gm)
    weights_gm = [g / gm_sum for g in gm]

    # Weighted sum vector & consistency vector
    weighted_sum = [sum(rows[i][j] * weights_gm[j] for j in range(n)) for i in range(n)]
    consistency_vector = [weighted_sum[i] / weights_gm[i] for i in range(n)]
    lambda_max_gm = sum(consistency_vector) / n

    ci_gm = 0.0 if n <= 1 else (lambda_max_gm - n) / (n - 1)
    ri = SAATY_RI.get(n, 0.0)
    cr_gm = 0.0 if (n <= 2 or ri == 0.0) else ci_gm / ri

    # --- 2. Principal Eigenvector Method (Ground Truth) ---
    if HAS_NUMPY:
        np_mat = np.array(rows, dtype=float)
        eig_vals, eig_vecs = np.linalg.eig(np_mat)
        max_idx = int(np.argmax(np.real(eig_vals)))
        lambda_max_exact = float(np.real(eig_vals[max_idx]))
        principal_vec = np.real(eig_vecs[:, max_idx])
        weights_exact_arr = principal_vec / np.sum(principal_vec)
        if weights_exact_arr[0] < 0:
            weights_exact_arr = -weights_exact_arr
        weights_exact = [float(w) for w in weights_exact_arr]
    else:
        lambda_max_exact, weights_exact = _principal_eigenvector_power_method(rows)

    ci_exact = 0.0 if n <= 1 else (lambda_max_exact - n) / (n - 1)
    cr_exact = 0.0 if (n <= 2 or ri == 0.0) else ci_exact / ri

    max_weight_diff = max(abs(weights_gm[i] - weights_exact[i]) for i in range(n))

    return {
        "n": n,
        "weights_geometric_mean": [round(float(w), 8) for w in weights_gm],
        "weights_exact_eigenvector": [round(float(w), 8) for w in weights_exact],
        "lambda_max_gm": round(lambda_max_gm, 8),
        "lambda_max_exact": round(lambda_max_exact, 8),
        "ci_gm": round(ci_gm, 8),
        "ci_exact": round(ci_exact, 8),
        "ri": ri,
        "cr_gm": round(cr_gm, 8),
        "cr_exact": round(cr_exact, 8),
        "is_consistent_gm": bool(cr_gm <= 0.10 or n <= 2),
        "max_weight_diff_gm_vs_exact": round(max_weight_diff, 8)
    }


def calculate_topsis(decision_matrix, weights, criteria_types: list[str]):
    """
    Standard Vector TOPSIS:
    - Normalization: r_ij = x_ij / sqrt(sum_k x_kj^2)
    - If a column is all zero, r_ij = 0
    - Weighted matrix: v_ij = w_j * r_ij
    - Ideal solutions (PIS / NIS)
    - Distances D+, D-
    - CC = D- / (D+ + D-)
    - Standard Competition Ranking (1, 2, 2, 4)
    """
    dm = _to_2d_list(decision_matrix)
    w = _to_1d_list(weights)
    m = len(dm)
    n = len(dm[0])
    assert len(w) == n, "Weights length must match criteria count"
    assert len(criteria_types) == n, "CriteriaTypes length must match criteria count"

    # Step 1: Vector normalization
    norm_matrix = [[0.0] * n for _ in range(m)]
    zero_columns = []

    for j in range(n):
        sq_sum = sum(dm[i][j] ** 2 for i in range(m))
        if sq_sum <= 1e-12:
            for i in range(m):
                norm_matrix[i][j] = 0.0
            zero_columns.append(j)
        else:
            denom = math.sqrt(sq_sum)
            for i in range(m):
                norm_matrix[i][j] = dm[i][j] / denom

    # Step 2: Weighted normalized matrix
    weighted_matrix = [[norm_matrix[i][j] * w[j] for j in range(n)] for i in range(m)]

    # Step 3: PIS and NIS
    pis = [0.0] * n
    nis = [0.0] * n

    for j in range(n):
        ctype = criteria_types[j].strip().lower()
        col = [weighted_matrix[i][j] for i in range(m)]
        if ctype == "benefit":
            pis[j] = max(col)
            nis[j] = min(col)
        elif ctype == "cost":
            pis[j] = min(col)
            nis[j] = max(col)
        else:
            raise ValueError(f"Unknown criteria type: {criteria_types[j]}")

    # Step 4: Distances to PIS and NIS
    d_plus = [0.0] * m
    d_minus = [0.0] * m
    cc = [0.0] * m

    for i in range(m):
        d_plus[i] = math.sqrt(sum((weighted_matrix[i][j] - pis[j]) ** 2 for j in range(n)))
        d_minus[i] = math.sqrt(sum((weighted_matrix[i][j] - nis[j]) ** 2 for j in range(n)))

        denom = d_plus[i] + d_minus[i]
        if denom <= 1e-12:
            cc[i] = 0.0
        else:
            cc[i] = d_minus[i] / denom

    # Step 5: Standard Competition Ranking (1, 2, 2, 4)
    # Sort indices by CC descending, then by D+ ascending
    sorted_indices = sorted(
        range(m),
        key=lambda i: (-cc[i], d_plus[i])
    )

    ranks = [0] * m
    for rank_idx, curr_i in enumerate(sorted_indices):
        if rank_idx > 0:
            prev_i = sorted_indices[rank_idx - 1]
            if abs(cc[curr_i] - cc[prev_i]) <= 1e-6 and abs(d_plus[curr_i] - d_plus[prev_i]) <= 1e-6:
                ranks[curr_i] = ranks[prev_i]
                continue
        ranks[curr_i] = rank_idx + 1

    return {
        "m_suppliers": m,
        "n_criteria": n,
        "normalized_matrix": [[round(float(v), 8) for v in row] for row in norm_matrix],
        "weighted_matrix": [[round(float(v), 8) for v in row] for row in weighted_matrix],
        "pis": [round(float(v), 8) for v in pis],
        "nis": [round(float(v), 8) for v in nis],
        "d_plus": [round(float(v), 8) for v in d_plus],
        "d_minus": [round(float(v), 8) for v in d_minus],
        "closeness_coefficients": [round(float(v), 8) for v in cc],
        "ranks": ranks,
        "zero_variance_columns": zero_columns
    }


def calculate_group_ahp_aij(matrices, expert_weights):
    """
    Group AHP Aggregation of Individual Judgments (AIJ) with Weighted Geometric Mean
    and geometric dispersion index sigma_ij.
    """
    k_count = len(matrices)
    assert k_count >= 2
    n = len(matrices[0])
    w_sum = sum(expert_weights)
    norm_weights = [w / w_sum for w in expert_weights]

    consensus_matrix = [[1.0 if i == j else 0.0 for j in range(n)] for i in range(n)]
    pair_consensus = []
    sigmas = []

    for i in range(n):
        for j in range(i + 1, n):
            weighted_log = sum(norm_weights[k] * math.log(matrices[k][i][j]) for k in range(k_count))
            agg_val = math.exp(weighted_log)
            consensus_matrix[i][j] = agg_val
            consensus_matrix[j][i] = 1.0 / agg_val

            log_agg = math.log(agg_val)
            weighted_sq_diff = sum(
                norm_weights[k] * ((math.log(matrices[k][i][j]) - log_agg) ** 2)
                for k in range(k_count)
            )
            sigma = math.exp(math.sqrt(max(0.0, weighted_sq_diff)))
            sigmas.append(sigma)
            pair_consensus.append({
                "row": i,
                "col": j,
                "aggregated_value": round(agg_val, 8),
                "geometric_std_dev": round(sigma, 8),
                "is_high_disagreement": bool(sigma > 1.5 + 1e-9)
            })

    ahp = calculate_ahp(consensus_matrix)
    mean_sigma = math.exp(sum(math.log(s) for s in sigmas) / len(sigmas)) if sigmas else 1.0
    max_sigma = max(sigmas) if sigmas else 1.0
    consensus_pct = round(100.0 * min(1.0, max(0.0, 1.0 - math.log(mean_sigma) / math.log(9.0))), 1)

    return {
        "normalized_expert_weights": [round(w, 8) for w in norm_weights],
        "consensus_matrix": [[round(v, 8) for v in row] for row in consensus_matrix],
        "weights_geometric_mean": ahp["weights_geometric_mean"],
        "lambda_max_gm": ahp["lambda_max_gm"],
        "ci_gm": ahp["ci_gm"],
        "cr_gm": ahp["cr_gm"],
        "is_consistent_gm": ahp["is_consistent_gm"],
        "mean_geometric_std_dev": round(mean_sigma, 8),
        "max_geometric_std_dev": round(max_sigma, 8),
        "high_disagreement_count": sum(1 for p in pair_consensus if p["is_high_disagreement"]),
        "consensus_score_percent": consensus_pct,
        "pair_consensus": pair_consensus
    }


def calculate_shannon_entropy_weights(decision_matrix, criteria_types):
    """Objective criterion weights via Shannon Entropy."""
    dm = _to_2d_list(decision_matrix)
    m = len(dm)
    n = len(dm[0])
    log_m = math.log(m) if m > 1 else 1.0
    divergences = [0.0] * n

    for j in range(n):
        col = [dm[i][j] for i in range(m)]
        min_v, max_v = min(col), max(col)
        span = max_v - min_v
        if span <= 1e-12 or m <= 1:
            divergences[j] = 0.0
            continue

        is_cost = criteria_types[j].strip().lower() == "cost"
        y = [(max_v - v) / span if is_cost else (v - min_v) / span for v in col]
        y_sum = sum(y)
        if y_sum <= 1e-12:
            divergences[j] = 0.0
            continue

        entropy_sum = 0.0
        for yi in y:
            p = yi / y_sum
            if p > 1e-12:
                entropy_sum += p * math.log(p)

        e = min(1.0, max(0.0, -entropy_sum / log_m))
        divergences[j] = max(0.0, 1.0 - e)

    total_div = sum(divergences)
    if total_div <= 1e-12:
        return [1.0 / n] * n
    return [d / total_div for d in divergences]


def calculate_hybrid_weights(ahp_weights, entropy_weights, alpha_ahp=0.5):
    """Linear combination of subjective AHP and objective Shannon Entropy weights."""
    raw = [max(1e-9, alpha_ahp * ahp_weights[j] + (1.0 - alpha_ahp) * entropy_weights[j]) for j in range(len(ahp_weights))]
    s = sum(raw)
    return [x / s for x in raw]


def _make_strictly_positive_weights(raw):
    pos = [max(w, 1e-6) for w in raw]
    s = sum(pos)
    return [w / s for w in pos]


def calculate_vikor(decision_matrix, weights, criteria_types, v=0.5):
    """VIKOR compromise ranking (S_i, R_i, Q_i, C1 acceptable advantage, C2 acceptable stability)."""
    dm = _to_2d_list(decision_matrix)
    w = _to_1d_list(weights)
    m = len(dm)
    n = len(dm[0])

    f_star = [0.0] * n
    f_minus = [0.0] * n
    for j in range(n):
        col = [dm[i][j] for i in range(m)]
        is_cost = criteria_types[j].strip().lower() == "cost"
        f_star[j] = min(col) if is_cost else max(col)
        f_minus[j] = max(col) if is_cost else min(col)

    s_vals = [0.0] * m
    r_vals = [0.0] * m
    for i in range(m):
        s = 0.0
        r = 0.0
        for j in range(n):
            denom = f_star[j] - f_minus[j]
            norm_diff = 0.0 if abs(denom) <= 1e-12 else (f_star[j] - dm[i][j]) / denom
            weighted = w[j] * norm_diff
            s += weighted
            if weighted > r:
                r = weighted
        s_vals[i] = s
        r_vals[i] = r

    s_star, s_minus = min(s_vals), max(s_vals)
    r_star, r_minus = min(r_vals), max(r_vals)
    s_span = s_minus - s_star
    r_span = r_minus - r_star

    q_vals = [
        v * (0.0 if s_span <= 1e-12 else (s_vals[i] - s_star) / s_span)
        + (1.0 - v) * (0.0 if r_span <= 1e-12 else (r_vals[i] - r_star) / r_span)
        for i in range(m)
    ]

    ordered = sorted(range(m), key=lambda i: (q_vals[i], s_vals[i], r_vals[i]))
    ranks = [0] * m
    for pos, idx in enumerate(ordered):
        if pos > 0:
            prev = ordered[pos - 1]
            if abs(q_vals[idx] - q_vals[prev]) <= 1e-6 and abs(s_vals[idx] - s_vals[prev]) <= 1e-6:
                ranks[idx] = ranks[prev]
                continue
        ranks[idx] = pos + 1

    dq = (1.0 / (m - 1)) if m > 1 else 0.0
    c1 = m < 2 or (q_vals[ordered[1]] - q_vals[ordered[0]] >= dq - 1e-9)
    best_idx = ordered[0]
    c2 = s_vals[best_idx] <= s_star + 1e-6 or r_vals[best_idx] <= r_star + 1e-6

    in_compromise = [False] * m
    if c1 and c2:
        for i in range(m):
            if ranks[i] == 1:
                in_compromise[i] = True
    elif c1 and not c2:
        in_compromise[ordered[0]] = True
        if m > 1:
            in_compromise[ordered[1]] = True
    else:
        in_compromise[ordered[0]] = True
        q0 = q_vals[ordered[0]]
        for pos in range(1, m):
            if q_vals[ordered[pos]] - q0 < dq + 1e-9:
                in_compromise[ordered[pos]] = True

    return {
        "v": v,
        "c1_acceptable_advantage": bool(c1),
        "c2_acceptable_stability": bool(c2),
        "s_values": [round(val, 8) for val in s_vals],
        "r_values": [round(val, 8) for val in r_vals],
        "q_values": [round(val, 8) for val in q_vals],
        "ranks": ranks,
        "in_compromise_set": in_compromise
    }


def _pivot_tableau(tab, basis, leave_row, enter_col):
    pivot_val = tab[leave_row][enter_col]
    cols = len(tab[0])
    for c in range(cols):
        tab[leave_row][c] /= pivot_val
    tab[leave_row][enter_col] = 1.0

    for r in range(len(tab)):
        if r == leave_row:
            continue
        factor = tab[r][enter_col]
        if abs(factor) <= 1e-14:
            continue
        for c in range(cols):
            tab[r][c] -= factor * tab[leave_row][c]
        tab[r][enter_col] = 0.0

    basis[leave_row] = enter_col


def _run_simplex_tableau(tab, basis, num_rows, obj_row, rhs_col, allowed_cols_limit):
    for _ in range(5000):
        enter_col = -1
        for c in range(allowed_cols_limit):
            if tab[obj_row][c] < -1e-9:
                enter_col = c
                break
        if enter_col < 0:
            break

        leave_row = -1
        best_ratio = float("inf")
        best_basis = 10**9
        for r in range(num_rows):
            entry = tab[r][enter_col]
            if entry <= 1e-9:
                continue
            rhs = max(0.0, tab[r][rhs_col])
            ratio = rhs / entry
            if ratio < best_ratio - 1e-11 or (abs(ratio - best_ratio) <= 1e-11 and basis[r] < best_basis):
                best_ratio = ratio
                best_basis = basis[r]
                leave_row = r

        if leave_row < 0:
            break

        _pivot_tableau(tab, basis, leave_row, enter_col)


def _solve_continuous_lp(
    closeness,
    step_prices,
    step_leads,
    lb,
    ub,
    total_units,
    budget_ceiling=None,
    max_weighted_lead_time=None,
):
    m = len(closeness)
    eff_upper = [float(u) for u in ub]
    min_q = [float(l) for l in lb]
    sum_min = sum(min_q)
    rem_demand = max(0.0, float(total_units) - sum_min)

    has_budget = budget_ceiling is not None and budget_ceiling > 0 and any(p > 1e-12 for p in step_prices)
    rem_budget = (float(budget_ceiling) - sum(step_prices[i] * min_q[i] for i in range(m))) if has_budget else 0.0
    if has_budget and rem_budget < -1e-6:
        return False, []
    rem_budget = max(0.0, rem_budget)

    has_lead = max_weighted_lead_time is not None and max_weighted_lead_time > 0 and any(t > 1e-12 for t in step_leads)
    rem_lead_rhs = (float(max_weighted_lead_time) * float(total_units) - sum(step_leads[i] * min_q[i] for i in range(m))) if has_lead else 0.0
    if has_lead and rem_lead_rhs < -1e-6:
        return False, []
    rem_lead_rhs = max(0.0, rem_lead_rhs)

    if rem_demand <= 1e-9:
        return True, min_q

    slack_count = m + (1 if has_budget else 0) + (1 if has_lead else 0)
    num_rows = 1 + slack_count
    a0_col = m + slack_count
    num_cols = a0_col + 1
    rhs_col = num_cols
    obj_row = num_rows

    tab = [[0.0] * (num_cols + 1) for _ in range(num_rows + 1)]
    basis = [0] * num_rows

    for j in range(m):
        tab[0][j] = 1.0
    tab[0][a0_col] = 1.0
    tab[0][rhs_col] = rem_demand
    basis[0] = a0_col

    for i in range(m):
        r = 1 + i
        tab[r][i] = 1.0
        tab[r][m + i] = 1.0
        tab[r][rhs_col] = max(0.0, eff_upper[i] - min_q[i])
        basis[r] = m + i

    next_row = 1 + m
    if has_budget:
        for j in range(m):
            tab[next_row][j] = step_prices[j]
        tab[next_row][m + next_row - 1] = 1.0
        tab[next_row][rhs_col] = rem_budget
        basis[next_row] = m + next_row - 1
        next_row += 1

    if has_lead:
        for j in range(m):
            tab[next_row][j] = step_leads[j]
        tab[next_row][m + next_row - 1] = 1.0
        tab[next_row][rhs_col] = rem_lead_rhs
        basis[next_row] = m + next_row - 1

    for j in range(m):
        tab[obj_row][j] = -1.0
    tab[obj_row][rhs_col] = -rem_demand

    _run_simplex_tableau(tab, basis, num_rows, obj_row, rhs_col, num_cols)
    if tab[obj_row][rhs_col] < -1e-6:
        return False, []

    for r in range(num_rows):
        if basis[r] == a0_col:
            for c in range(a0_col):
                if abs(tab[r][c]) > 1e-8:
                    _pivot_tableau(tab, basis, r, c)
                    break

    max_cc = max(closeness) if closeness else 1.0
    cc_scale = (1.0 / max_cc) if max_cc > 1e-12 else 1.0
    for c in range(rhs_col + 1):
        tab[obj_row][c] = 0.0
    for j in range(m):
        tab[obj_row][j] = -closeness[j] * cc_scale

    for r in range(num_rows):
        basic_col = basis[r]
        coeff = tab[obj_row][basic_col]
        if abs(coeff) > 1e-12:
            for c in range(rhs_col + 1):
                tab[obj_row][c] -= coeff * tab[r][c]

    _run_simplex_tableau(tab, basis, num_rows, obj_row, rhs_col, a0_col)

    shifted_x = [0.0] * m
    for r in range(num_rows):
        if basis[r] < m:
            shifted_x[basis[r]] = max(0.0, tab[r][rhs_col])

    return True, [max(min_q[i], min(eff_upper[i], min_q[i] + shifted_x[i])) for i in range(m)]


def solve_order_allocation_lp(
    closeness,
    unit_prices,
    lead_times,
    min_quantities,
    max_capacities,
    total_demand,
    max_share_percent,
    budget_ceiling=None,
    max_weighted_lead_time=None,
    quantity_step=0.01,
    require_integer=False,
):
    """Quantized LP Branch-and-Bound verifier + HHI using exact Decimal arithmetic."""
    m = len(closeness)
    step_dec = Decimal("1") if require_integer else Decimal(str(quantity_step))
    demand_dec = Decimal(str(total_demand))
    if demand_dec % step_dec != 0:
        return {"is_feasible": False, "solver_status": "InvalidInput"}

    total_units = int(demand_dec // step_dec)
    share_pct = Decimal(str(max_share_percent))
    share_cap = (share_pct / Decimal("100")) * demand_dec

    cc_dec = [Decimal(str(c)) for c in closeness]
    price_dec = [Decimal(str(p)) for p in unit_prices]
    lead_dec = [Decimal(str(t)) for t in lead_times]
    min_dec = [Decimal(str(q)) for q in min_quantities]
    cap_dec = [Decimal(str(q)) for q in max_capacities]
    budget_dec = Decimal(str(budget_ceiling)) if budget_ceiling is not None else None
    max_lead_dec = Decimal(str(max_weighted_lead_time)) if max_weighted_lead_time is not None else None

    eff_cap = [min(cap_dec[i], share_cap) for i in range(m)]
    lb = [int((min_dec[i] / step_dec).__ceil__()) for i in range(m)]
    ub = [int((eff_cap[i] / step_dec).__floor__()) for i in range(m)]

    if any(lb[i] > ub[i] for i in range(m)) or sum(lb) > total_units or sum(ub) < total_units:
        return {"is_feasible": False, "solver_status": "Infeasible"}

    step_prices = [float(price_dec[i] * step_dec) for i in range(m)]
    step_leads = [float(lead_dec[i] * step_dec) for i in range(m)]
    lp_budget = (float(budget_dec) + 1e-7) if budget_dec is not None else None
    lp_lead = (float(max_lead_dec) + 1e-9) if max_lead_dec is not None else None

    def round2(val):
        return val.quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)

    def eval_decimal(k_vec):
        if sum(k_vec) != total_units:
            return None
        tvp = Decimal("0")
        exact_cost = Decimal("0")
        rounded_cost = Decimal("0")
        lead_sum = Decimal("0")
        for i in range(m):
            q = Decimal(k_vec[i]) * step_dec
            if q < min_dec[i] or q > eff_cap[i]:
                return None
            tvp += q * cc_dec[i]
            lc = q * price_dec[i]
            exact_cost += lc
            rounded_cost += round2(lc)
            lead_sum += q * lead_dec[i]
        if budget_dec is not None and (exact_cost > budget_dec or rounded_cost > budget_dec):
            return None
        if max_lead_dec is not None and lead_sum > max_lead_dec * demand_dec:
            return None
        return tvp, rounded_cost

    best_k = None
    best_tvp = None
    best_cost = None
    best_tvp_double = float("-inf")

    def consider(k_vec):
        nonlocal best_k, best_tvp, best_cost, best_tvp_double
        res = eval_decimal(k_vec)
        if res is None:
            return
        tvp, cost = res
        if best_k is None or tvp > best_tvp or (tvp == best_tvp and cost < best_cost) or (tvp == best_tvp and cost == best_cost and k_vec > best_k):
            best_k = list(k_vec)
            best_tvp = tvp
            best_cost = cost
            best_tvp_double = float(tvp / step_dec)

    ok_root, q_root = _solve_continuous_lp(closeness, step_prices, step_leads, lb, ub, total_units, lp_budget, lp_lead)
    if not ok_root:
        return {"is_feasible": False, "solver_status": "Infeasible"}

    # Primal rounding + repair helper
    def try_heuristic(step_q, n_lb, n_ub):
        k0 = [max(n_lb[i], min(n_ub[i], int(math.floor(step_q[i] + 1e-9)))) for i in range(m)]
        rem = total_units - sum(k0)
        if rem < 0:
            return
        for order in (
            sorted(range(m), key=lambda i: (step_q[i] - k0[i], cc_dec[i]), reverse=True),
            sorted(range(m), key=lambda i: (price_dec[i], -cc_dec[i])),
        ):
            cand = list(k0)
            left = rem
            for i in order:
                if left == 0:
                    break
                add = min(left, n_ub[i] - cand[i])
                cand[i] += add
                left -= add
            if left != 0:
                continue
            for _ in range(100):
                if eval_decimal(cand) is not None:
                    break
                cur_exact = sum((Decimal(cand[i]) * step_dec) * price_dec[i] for i in range(m))
                cur_round = sum(round2((Decimal(cand[i]) * step_dec) * price_dec[i]) for i in range(m))
                cur_lead = sum((Decimal(cand[i]) * step_dec) * lead_dec[i] for i in range(m))
                ex_c = max(Decimal("0"), max(cur_exact, cur_round) - budget_dec) if budget_dec is not None else Decimal("0")
                ex_l = max(Decimal("0"), cur_lead - max_lead_dec * demand_dec) if max_lead_dec is not None else Decimal("0")
                moved = False
                best_pair = None
                for d in range(m):
                    if cand[d] <= n_lb[d]:
                        continue
                    for r in range(m):
                        if d == r or cand[r] >= n_ub[r]:
                            continue
                        cand[d] -= 1
                        cand[r] += 1
                        nx_c = max(Decimal("0"), max(
                            sum((Decimal(cand[i]) * step_dec) * price_dec[i] for i in range(m)),
                            sum(round2((Decimal(cand[i]) * step_dec) * price_dec[i]) for i in range(m)),
                        ) - budget_dec) if budget_dec is not None else Decimal("0")
                        nx_l = max(Decimal("0"), sum((Decimal(cand[i]) * step_dec) * lead_dec[i] for i in range(m)) - max_lead_dec * demand_dec) if max_lead_dec is not None else Decimal("0")
                        if nx_c < ex_c or (nx_c == ex_c and nx_l < ex_l):
                            key = (1 if nx_c == 0 and nx_l == 0 else 0, cc_dec[r] - cc_dec[d])
                            if best_pair is None or key > best_pair[0]:
                                best_pair = (key, d, r)
                        cand[d] += 1
                        cand[r] -= 1
                if best_pair is None:
                    break
                _, d, r = best_pair
                cand[d] -= 1
                cand[r] += 1
            consider(cand)

    try_heuristic(q_root, lb, ub)
    root_ub = sum(closeness[i] * q_root[i] for i in range(m))
    heap = [(-root_ub, 0, list(lb), list(ub), q_root)]
    seq = 1
    nodes = 0
    while heap and nodes < 4000:
        neg_ub, _, n_lb, n_ub, n_q = heapq.heappop(heap)
        nodes += 1
        node_ub = -neg_ub
        if best_k is not None and node_ub < best_tvp_double - 1e-7 * max(1.0, abs(node_ub)):
            break
        try_heuristic(n_q, n_lb, n_ub)
        b_idx = -1
        best_frac = 1e-6
        for i in range(m):
            if n_lb[i] < n_ub[i]:
                frac = abs(n_q[i] - round(n_q[i]))
                if frac > best_frac:
                    best_frac = frac
                    b_idx = i
        if b_idx < 0:
            widest = 0
            for i in range(m):
                if n_ub[i] - n_lb[i] > widest:
                    widest = n_ub[i] - n_lb[i]
                    b_idx = i
        if b_idx < 0:
            consider(n_lb)
            continue
        lo, hi = n_lb[b_idx], n_ub[b_idx]
        raw = n_q[b_idx]
        if abs(raw - round(raw)) > 1e-7:
            split = max(lo, min(hi - 1, int(math.floor(raw))))
        else:
            split = min(hi - 1, (lo + hi) // 2)
        for c_lo, c_hi in ((lo, split), (split + 1, hi)):
            if c_lo > c_hi:
                continue
            c_lb = list(n_lb)
            c_ub = list(n_ub)
            c_lb[b_idx] = c_lo
            c_ub[b_idx] = c_hi
            if sum(c_lb) > total_units or sum(c_ub) < total_units:
                continue
            if c_lb == c_ub:
                consider(c_lb)
                continue
            ok_c, q_c = _solve_continuous_lp(closeness, step_prices, step_leads, c_lb, c_ub, total_units, lp_budget, lp_lead)
            if not ok_c:
                continue
            c_ub_val = sum(closeness[i] * q_c[i] for i in range(m))
            if best_k is not None and c_ub_val < best_tvp_double - 1e-7 * max(1.0, abs(c_ub_val)):
                continue
            rounded = [max(c_lb[i], min(c_ub[i], int(round(q_c[i])))) for i in range(m)]
            if all(abs(q_c[i] - rounded[i]) <= 1e-6 for i in range(m)) and eval_decimal(rounded) is not None:
                consider(rounded)
                continue
            heapq.heappush(heap, (-c_ub_val, seq, c_lb, c_ub, q_c))
            seq += 1

    if best_k is None:
        return {"is_feasible": False, "solver_status": "Infeasible" if not heap else "Unresolved"}

    solver_status = "Optimal" if (not heap or (-heap[0][0]) < best_tvp_double - 1e-7 * max(1.0, abs(best_tvp_double))) else "Feasible"
    q_decs = [Decimal(best_k[i]) * step_dec for i in range(m)]
    rounded_q = [float(round(q, 2)) for q in q_decs]
    total_tvp = round(float(sum(q_decs[i] * cc_dec[i] for i in range(m))), 4)
    total_cost = round(float(sum(round2(q_decs[i] * price_dec[i]) for i in range(m))), 2)
    weighted_lead = round(float(sum(q_decs[i] * lead_dec[i] for i in range(m)) / demand_dec), 2) if any(t > 1e-9 for t in lead_times) else None
    hhi_raw = sum(((float(q) / total_demand) * 100.0) ** 2 for q in q_decs if q > 0)
    hhi = round(hhi_raw, 1)
    band = "Diversified" if hhi < 5000.0 else ("Moderate Concentration" if hhi <= 7500.0 else "High Concentration")

    return {
        "is_feasible": True,
        "solver_status": solver_status,
        "quantity_step": float(step_dec),
        "closeness": closeness,
        "unit_prices": unit_prices,
        "lead_times": lead_times,
        "min_quantities": min_quantities,
        "max_capacities": max_capacities,
        "total_demand": total_demand,
        "max_share_percent": float(max_share_percent),
        "budget_ceiling": budget_ceiling,
        "max_weighted_lead_time": max_weighted_lead_time,
        "quantities": rounded_q,
        "shares_percent": [round((q / total_demand) * 100.0, 2) for q in rounded_q],
        "total_tvp": total_tvp,
        "total_cost": total_cost,
        "weighted_lead_time": weighted_lead,
        "hhi": hhi,
        "concentration_band": band,
    }


def _to_average_ranks(values):
    n = len(values)
    indexed = sorted(((v, i) for i, v in enumerate(values)), key=lambda x: x[0])
    ranks = [0.0] * n
    i = 0
    while i < n:
        j = i + 1
        while j < n and abs(indexed[j][0] - indexed[i][0]) <= 1e-9:
            j += 1
        avg_rank = ((i + 1) + j) / 2.0
        for k in range(i, j):
            ranks[indexed[k][1]] = avg_rank
        i = j
    return ranks


def compute_spearman_rho(x, y):
    n = len(x)
    rx = _to_average_ranks(x)
    ry = _to_average_ranks(y)
    mx = sum(rx) / n
    my = sum(ry) / n
    num = sum((rx[i] - mx) * (ry[i] - my) for i in range(n))
    dx = sum((rx[i] - mx) ** 2 for i in range(n))
    dy = sum((ry[i] - my) ** 2 for i in range(n))
    if dx <= 1e-12 and dy <= 1e-12:
        return 1.0
    if dx <= 1e-12 or dy <= 1e-12:
        return 0.0
    return max(-1.0, min(1.0, num / math.sqrt(dx * dy)))


def compute_kendall_tau_b(x, y):
    n = len(x)
    conc = disc = tx = ty = tb = 0
    for i in range(n):
        for j in range(i + 1, n):
            dx = x[i] - x[j]
            dy = y[i] - y[j]
            is_tx = abs(dx) <= 1e-9
            is_ty = abs(dy) <= 1e-9
            if is_tx and is_ty:
                tb += 1
            elif is_tx:
                tx += 1
            elif is_ty:
                ty += 1
            elif dx * dy > 0:
                conc += 1
            else:
                disc += 1
    denom = math.sqrt((conc + disc + tx) * (conc + disc + ty))
    if denom <= 1e-12:
        return 1.0 if tb == n * (n - 1) // 2 else 0.0
    return max(-1.0, min(1.0, (conc - disc) / denom))


def calculate_evaluator_log_divergence(expert_matrix, consensus_matrix):
    """RMS logarithmic divergence D_k and extreme Saaty scale usage vs council matrix."""
    n = len(expert_matrix)
    pair_count = n * (n - 1) // 2
    if n < 2 or len(consensus_matrix) != n or pair_count == 0:
        return {
            "divergence_index": 0.0,
            "extreme_judgment_percent": 0.0,
            "bias_alert_level": "Aligned"
        }

    sum_sq = 0.0
    extreme_count = 0
    for i in range(n):
        for j in range(i + 1, n):
            exp_val = max(float(expert_matrix[i][j]), 1e-9)
            con_val = max(float(consensus_matrix[i][j]), 1e-9)
            diff = math.log(exp_val) - math.log(con_val)
            sum_sq += diff * diff
            if exp_val >= 6.9995 or exp_val <= 0.1430:
                extreme_count += 1

    d_k = math.sqrt(sum_sq / pair_count)
    extreme_pct = math.floor((extreme_count * 100.0 / pair_count) * 10.0 + 0.5) / 10.0
    if d_k >= math.log(2.5):
        alert = "High Divergence"
    elif d_k >= math.log(1.75):
        alert = "Moderate Divergence"
    else:
        alert = "Aligned"

    return {
        "divergence_index": round(d_k, 4),
        "extreme_judgment_percent": round(extreme_pct, 1),
        "bias_alert_level": alert
    }


def calculate_ols_trend_and_risk(closeness_series, attention_ratio, max_neg_delta_abs, approved_wins):
    """OLS Closeness Coefficient forecast + 4-component 0-100 supplier risk classifier."""
    k = len(closeness_series)
    if k == 0:
        return {
            "risk_score": 0,
            "risk_band": "Unrated (New)",
            "ols_slope": None,
            "predicted_next": None,
            "std_dev": None
        }

    mean_y = sum(closeness_series) / k
    last_y = closeness_series[-1]
    c_eff = 0.6 * last_y + 0.4 * mean_y
    closeness_risk = max(0.0, min(1.0, (0.75 - c_eff) / 0.55)) * 40.0

    if k >= 2:
        mean_x = (k - 1) / 2.0
        num = sum((t - mean_x) * (closeness_series[t] - mean_y) for t in range(k))
        den = sum((t - mean_x) ** 2 for t in range(k))
        beta1 = num / den if den > 0 else 0.0
        beta0 = mean_y - beta1 * mean_x
        pred_next = max(0.0, min(1.0, beta0 + beta1 * k))
        std_dev = math.sqrt(sum((y - mean_y) ** 2 for y in closeness_series) / k)
        slope_risk = max(0.0, min(1.0, -beta1 / 0.08)) * 15.0
        vol_risk = max(0.0, min(1.0, std_dev / 0.15)) * 10.0
        trajectory_risk = slope_risk + vol_risk
    else:
        beta1 = None
        pred_next = max(0.0, min(1.0, last_y))
        std_dev = None
        trajectory_risk = 8.0

    safe_att = max(0.0, min(1.0, float(attention_ratio)))
    safe_neg = max(0.0, float(max_neg_delta_abs))
    benchmark_risk = max(0.0, min(25.0, safe_att * 15.0 + max(0.0, min(1.0, safe_neg / 0.25)) * 10.0))

    win_rate = float(approved_wins) / k
    win_history_risk = (1.0 - max(0.0, min(1.0, win_rate / 0.50))) * 10.0

    raw_risk = closeness_risk + trajectory_risk + benchmark_risk + win_history_risk
    risk_score = int(max(0, min(100, math.floor(raw_risk + 0.5))))
    if risk_score <= 32:
        risk_band = "Low Risk"
    elif risk_score <= 60:
        risk_band = "Moderate Risk"
    else:
        risk_band = "High Risk"

    return {
        "risk_score": risk_score,
        "risk_band": risk_band,
        "ols_slope": round(beta1, 8) if beta1 is not None else None,
        "predicted_next": round(pred_next, 8),
        "std_dev": round(std_dev, 8) if std_dev is not None else None
    }


def main():
    benchmarks = {}

    print("===============================================================")
    print(" 1. VERIFYING AHP ALGORITHMS (Geometric Mean vs Eigenvector)")
    print("===============================================================")

    # AHP Benchmark 1: Consistent 3x3
    m1 = [
        [1.0, 2.0, 4.0],
        [0.5, 1.0, 2.0],
        [0.25, 0.5, 1.0]
    ]
    r1 = calculate_ahp(m1)
    benchmarks["ahp_consistent_3x3"] = r1
    print(f"AHP 3x3 Consistent: CR = {r1['cr_gm']}, Weights = {r1['weights_geometric_mean']}")
    print(f"  GM vs Exact Diff: {r1['max_weight_diff_gm_vs_exact']} (< 1e-4)")

    # AHP Benchmark 2: Standard Saaty 4x4
    m2 = [
        [1.0, 3.0, 5.0, 7.0],
        [1.0 / 3.0, 1.0, 3.0, 5.0],
        [1.0 / 5.0, 1.0 / 3.0, 1.0, 3.0],
        [1.0 / 7.0, 1.0 / 5.0, 1.0 / 3.0, 1.0]
    ]
    r2 = calculate_ahp(m2)
    benchmarks["ahp_saaty_4x4"] = r2
    print(f"AHP 4x4 Saaty: CR = {r2['cr_gm']} (Expected < 0.10: {r2['is_consistent_gm']})")
    print(f"  Weights GM:    {r2['weights_geometric_mean']}")
    print(f"  Weights Exact: {r2['weights_exact_eigenvector']}")
    print(f"  GM vs Exact Diff: {r2['max_weight_diff_gm_vs_exact']}")

    # AHP Benchmark 3: Inconsistent 3x3 (CR > 0.10)
    m3 = [
        [1.0, 9.0, 1.0],
        [1.0 / 9.0, 1.0, 9.0],
        [1.0, 1.0 / 9.0, 1.0]
    ]
    r3 = calculate_ahp(m3)
    benchmarks["ahp_inconsistent_3x3"] = r3
    print(f"AHP 3x3 Inconsistent: CR = {r3['cr_gm']} (Expected > 0.10: not {r3['is_consistent_gm']})")

    # AHP Benchmark 4: 2x2
    m4 = [
        [1.0, 3.0],
        [1.0 / 3.0, 1.0]
    ]
    r4 = calculate_ahp(m4)
    benchmarks["ahp_2x2"] = r4
    print(f"AHP 2x2: CR = {r4['cr_gm']}, Weights = {r4['weights_geometric_mean']}")

    print("\n===============================================================")
    print(" 2. VERIFYING TOPSIS ALGORITHMS")
    print("===============================================================")

    # TOPSIS Benchmark 1: 3 Suppliers x 4 Criteria (2 Benefit, 2 Cost)
    # C1 (Cost): Unit Price
    # C2 (Benefit): Quality Score
    # C3 (Cost): Delivery Lead Time
    # C4 (Benefit): Supply Capacity
    dm1 = [
        [250.0, 8.5, 14.0, 9.0],   # Supplier 1 (SUP01)
        [200.0, 7.0, 21.0, 8.0],   # Supplier 2 (SUP02)
        [300.0, 9.5, 7.0,  7.5]    # Supplier 3 (SUP03)
    ]
    w1 = [0.35, 0.30, 0.20, 0.15]
    types1 = ["Cost", "Benefit", "Cost", "Benefit"]

    t1 = calculate_topsis(dm1, w1, types1)
    benchmarks["topsis_3x4_benchmark"] = t1
    print(f"TOPSIS 3x4:")
    print(f"  PIS: {t1['pis']}")
    print(f"  NIS: {t1['nis']}")
    for idx, (cc, r, dp, dm) in enumerate(zip(t1['closeness_coefficients'], t1['ranks'], t1['d_plus'], t1['d_minus'])):
        print(f"  Supplier {idx+1}: D+={dp:.6f}, D-={dm:.6f}, CC={cc:.6f}, Rank={r}")

    # TOPSIS Benchmark 2: Standard Competition Ranking Ties (1, 2, 2, 4)
    dm_tie = [
        [10.0, 100.0],  # Supplier 1 (Best)
        [8.0,  150.0],  # Supplier 2 (Tied)
        [8.0,  150.0],  # Supplier 3 (Tied with 2)
        [5.0,  250.0]   # Supplier 4 (Worst)
    ]
    w_tie = [0.5, 0.5]
    types_tie = ["Benefit", "Cost"]
    t_tie = calculate_topsis(dm_tie, w_tie, types_tie)
    benchmarks["topsis_tie_1224"] = t_tie
    print(f"\nTOPSIS Tie-break (Standard Competition Ranking):")
    print(f"  CCs: {t_tie['closeness_coefficients']}")
    print(f"  Ranks: {t_tie['ranks']} (Expected: [1, 2, 2, 4])")

    # TOPSIS Benchmark 3: Zero-variance Column (All-zero in one criterion)
    dm_zero = [
        [0.0, 8.0, 15.0],
        [0.0, 6.0, 20.0],
        [0.0, 9.0, 10.0]
    ]
    w_zero = [0.2, 0.4, 0.4]
    types_zero = ["Cost", "Benefit", "Cost"]
    t_zero = calculate_topsis(dm_zero, w_zero, types_zero)
    benchmarks["topsis_zero_column"] = t_zero
    print(f"\nTOPSIS Zero Column (Criterion 1 is all 0):")
    print(f"  Zero columns: {t_zero['zero_variance_columns']}")
    print(f"  Ranks: {t_zero['ranks']}")
    print(f"  CCs: {t_zero['closeness_coefficients']}")

    # TOPSIS Benchmark 4: All suppliers identical (D+ + D- = 0)
    dm_identical = [
        [10.0, 100.0],
        [10.0, 100.0],
        [10.0, 100.0]
    ]
    t_ident = calculate_topsis(dm_identical, [0.5, 0.5], ["Benefit", "Cost"])
    benchmarks["topsis_identical_suppliers"] = t_ident
    print(f"\nTOPSIS Identical Suppliers (All equal):")
    print(f"  CCs: {t_ident['closeness_coefficients']} (All 0.0)")
    print(f"  Ranks: {t_ident['ranks']} (All 1)")

    print("\n===============================================================")
    print(" 3. VERIFYING GROUP AHP (AIJ) & CROSS-VALIDATION (VIKOR / ENTROPY)")
    print("===============================================================")

    # Group AHP Benchmark: 3 experts with weighted votes (0.5, 0.3, 0.2) on 4 criteria
    g_m1 = [
        [1.0, 3.0, 5.0, 7.0],
        [1.0 / 3.0, 1.0, 3.0, 5.0],
        [1.0 / 5.0, 1.0 / 3.0, 1.0, 3.0],
        [1.0 / 7.0, 1.0 / 5.0, 1.0 / 3.0, 1.0]
    ]
    g_m2 = [
        [1.0, 2.0, 4.0, 6.0],
        [0.5, 1.0, 2.0, 4.0],
        [0.25, 0.5, 1.0, 2.0],
        [1.0 / 6.0, 0.25, 0.5, 1.0]
    ]
    g_m3 = [
        [1.0, 1.0 / 2.0, 5.0, 3.0],
        [2.0, 1.0, 4.0, 3.0],
        [1.0 / 5.0, 0.25, 1.0, 2.0],
        [1.0 / 3.0, 1.0 / 3.0, 0.5, 1.0]
    ]
    g_res = calculate_group_ahp_aij([g_m1, g_m2, g_m3], [0.5, 0.3, 0.2])
    benchmarks["group_ahp_aij_3x4"] = g_res
    print(f"Group AHP AIJ (3 experts, 4x4): CR = {g_res['cr_gm']}, Consensus = {g_res['consensus_score_percent']}%, HighDisagreement = {g_res['high_disagreement_count']}")

    # Cross-Method Validation Benchmark (4 suppliers x 4 criteria)
    cv_dm = [
        [210.0, 8.8, 12.0, 9.2],
        [185.0, 7.4, 18.0, 8.1],
        [240.0, 9.4, 9.0, 8.9],
        [225.0, 8.1, 15.0, 7.5]
    ]
    cv_w = [0.35, 0.30, 0.20, 0.15]
    cv_types = ["Cost", "Benefit", "Cost", "Benefit"]
    entropy_w = calculate_shannon_entropy_weights(cv_dm, cv_types)
    hybrid_w = calculate_hybrid_weights(cv_w, entropy_w, 0.5)
    t_ahp = calculate_topsis(cv_dm, cv_w, cv_types)
    t_ent = calculate_topsis(cv_dm, _make_strictly_positive_weights(entropy_w), cv_types)
    t_hyb = calculate_topsis(cv_dm, _make_strictly_positive_weights(hybrid_w), cv_types)
    v_ahp = calculate_vikor(cv_dm, cv_w, cv_types, 0.5)

    r_ahp_neg = [-float(r) for r in t_ahp["ranks"]]
    r_vikor_neg = [-float(r) for r in v_ahp["ranks"]]
    r_ent_neg = [-float(r) for r in t_ent["ranks"]]
    r_hyb_neg = [-float(r) for r in t_hyb["ranks"]]

    benchmarks["cross_validation_4x4"] = {
        "entropy_weights": [round(val, 8) for val in entropy_w],
        "hybrid_weights": [round(val, 8) for val in hybrid_w],
        "topsis_ahp_ranks": t_ahp["ranks"],
        "topsis_entropy_ranks": t_ent["ranks"],
        "topsis_hybrid_ranks": t_hyb["ranks"],
        "vikor": v_ahp,
        "spearman_topsis_vs_vikor": round(compute_spearman_rho(r_ahp_neg, r_vikor_neg), 8),
        "kendall_topsis_vs_vikor": round(compute_kendall_tau_b(r_ahp_neg, r_vikor_neg), 8),
        "spearman_ahp_vs_entropy": round(compute_spearman_rho(r_ahp_neg, r_ent_neg), 8),
        "kendall_ahp_vs_entropy": round(compute_kendall_tau_b(r_ahp_neg, r_ent_neg), 8),
        "spearman_ahp_vs_hybrid": round(compute_spearman_rho(r_ahp_neg, r_hyb_neg), 8),
        "kendall_ahp_vs_hybrid": round(compute_kendall_tau_b(r_ahp_neg, r_hyb_neg), 8)
    }
    print(f"Cross-Validation (4x4): VIKOR Q = {v_ahp['q_values']}, Spearman(TOPSIS, VIKOR) = {benchmarks['cross_validation_4x4']['spearman_topsis_vs_vikor']}")

    # Phase 3 ML & Statistical Diagnostics Benchmarks
    div_g3 = calculate_evaluator_log_divergence(g_m3, g_res["consensus_matrix"])
    low_risk_series = [0.68, 0.74, 0.79, 0.83]
    high_risk_series = [0.66, 0.54, 0.43, 0.35]
    low_risk_res = calculate_ols_trend_and_risk(low_risk_series, 0.0, 0.0, 3)
    high_risk_res = calculate_ols_trend_and_risk(high_risk_series, 0.75, 0.22, 0)
    benchmarks["phase3_ml_diagnostics"] = {
        "evaluator_g_m3_divergence": div_g3,
        "low_risk_series": low_risk_series,
        "low_risk_supplier": low_risk_res,
        "high_risk_series": high_risk_series,
        "high_risk_supplier": high_risk_res
    }
    print(f"Phase 3 Diagnostics: Expert3 Divergence = {div_g3['divergence_index']} ({div_g3['bias_alert_level']}), LowRisk = {low_risk_res['risk_score']}, HighRisk = {high_risk_res['risk_score']}")

    # Phase 4 Multi-Sourcing LP Order Allocation Benchmark (4 suppliers with diversification + budget + lead time constraints)
    lp_res = solve_order_allocation_lp(
        closeness=[0.86, 0.72, 0.58, 0.44],
        unit_prices=[140.0, 112.0, 96.0, 88.0],
        lead_times=[14.0, 9.0, 6.0, 12.0],
        min_quantities=[100.0, 50.0, 0.0, 0.0],
        max_capacities=[600.0, 500.0, 450.0, 400.0],
        total_demand=1000.0,
        max_share_percent=45.0,
        budget_ceiling=116000.0,
        max_weighted_lead_time=10.5,
    )
    benchmarks["phase4_order_allocation_lp"] = lp_res
    print(f"Phase 4 Order Allocation LP: Quantities = {lp_res['quantities']}, TVP = {lp_res['total_tvp']}, Cost = {lp_res['total_cost']}, HHI = {lp_res['hhi']}")

    # Save or check JSON
    parser = argparse.ArgumentParser(description="Verify MCDM mathematical benchmarks")
    parser.add_argument("--output", type=Path, default=None, help="Output JSON path (defaults to tools/verify/mcdm_benchmarks.json when --check is not set)")
    parser.add_argument("--check", nargs="?", const="tools/verify/mcdm_benchmarks.json", default=None, help="Compare generated benchmarks against baseline JSON without overwriting it")
    args = parser.parse_args()

    generated_json = json.dumps(benchmarks, indent=2)

    if args.output is not None:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with open(args.output, "w", encoding="utf-8", newline="\n") as f:
            f.write(generated_json)
        print(f"\n[OK] Benchmarks written to {args.output}")
    elif args.check is None:
        out_dir = Path("tools/verify")
        out_dir.mkdir(parents=True, exist_ok=True)
        out_file = out_dir / "mcdm_benchmarks.json"
        with open(out_file, "w", encoding="utf-8", newline="\n") as f:
            f.write(generated_json)
        print(f"\n[OK] Benchmarks saved successfully to {out_file}")

    if args.check is not None:
        baseline_path = Path(args.check)
        if not baseline_path.exists():
            print(f"\n[FAIL] Baseline file does not exist: {baseline_path}")
            sys.exit(1)
        baseline_obj = json.loads(baseline_path.read_text(encoding="utf-8"))
        if baseline_obj != benchmarks:
            print(f"\n[FAIL] Generated benchmarks differ from {baseline_path}")
            sys.exit(1)
        print(f"\n[OK] Benchmarks match baseline {baseline_path} exactly.")


if __name__ == "__main__":
    main()
