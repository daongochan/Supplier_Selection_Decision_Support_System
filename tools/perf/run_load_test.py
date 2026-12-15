#!/usr/bin/env python3
"""
tools/perf/run_load_test.py

Concurrent load test harness for Supplier Selection DSS.
Supports two explicit execution profiles:
  - smoke:     Safe short multi-user verification against an isolated local instance
               (default: 6 VUs for 15s, verifying p95 < 2000ms and 0 unexpected 5xx).
  - reference: Full staging reference soak (25 VUs x 30m -> 50 VUs x 10m = 40m total),
               requires --confirm-reference so it is never run accidentally on dev laptops.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
import http.cookiejar
import json
import math
import re
import ssl
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request


class NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


@dataclass
class FlowStats:
    latencies_ms: list[float] = field(default_factory=list)
    ok_count: int = 0
    err_redirect_or_auth: int = 0
    err_4xx: int = 0
    err_5xx: int = 0
    net_err: int = 0
    lock: threading.Lock = field(default_factory=threading.Lock)

    def record(self, elapsed_ms: float, status: int | None) -> None:
        with self.lock:
            self.latencies_ms.append(elapsed_ms)
            if status is None:
                self.net_err += 1
            elif status == 200:
                self.ok_count += 1
            elif 300 <= status < 400:
                self.err_redirect_or_auth += 1
            elif 400 <= status < 500:
                self.err_4xx += 1
            else:
                self.err_5xx += 1


def percentile(values: list[float], p: float) -> float:
    if not values:
        return 0.0
    s = sorted(values)
    idx = (len(s) - 1) * p
    lo = math.floor(idx)
    hi = math.ceil(idx)
    if lo == hi:
        return s[lo]
    return s[lo] + (s[hi] - s[lo]) * (idx - lo)


class SessionClient:
    def __init__(self, base_url: str, insecure: bool = False):
        self.base_url = base_url.rstrip("/")
        self.jar = http.cookiejar.CookieJar()
        handlers = [urllib.request.HTTPCookieProcessor(self.jar), NoRedirectHandler()]
        if insecure:
            ctx = ssl._create_unverified_context()
            handlers.append(urllib.request.HTTPSHandler(context=ctx))
        self.opener = urllib.request.build_opener(*handlers)
        self.antiforgery_token: str | None = None

    def request(self, method: str, path: str, body: bytes | None = None, headers: dict[str, str] | None = None, timeout: float = 15.0) -> tuple[int, bytes, str]:
        url = self.base_url + path
        req = urllib.request.Request(url, data=body, method=method, headers=headers or {})
        try:
            with self.opener.open(req, timeout=timeout) as resp:
                return resp.getcode(), resp.read(), resp.headers.get("Location", "")
        except urllib.error.HTTPError as e:
            loc = e.headers.get("Location", "") if e.headers else ""
            return e.code, e.read(), loc

    def login(self, username: str, password: str) -> None:
        code, html_bytes, _ = self.request("GET", "/Account/Login")
        if code != 200:
            raise RuntimeError(f"GET /Account/Login returned HTTP {code}")
        html = html_bytes.decode("utf-8", errors="replace")
        m = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', html)
        if not m:
            raise RuntimeError("Missing __RequestVerificationToken on /Account/Login")
        token = m.group(1)
        payload = urllib.parse.urlencode({
            "__RequestVerificationToken": token,
            "Username": username,
            "Password": password,
        }).encode("utf-8")
        pcode, body, loc = self.request("POST", "/Account/Login", body=payload, headers={"Content-Type": "application/x-www-form-urlencoded"})
        if pcode not in (200, 302) or b"Invalid login attempt" in body or "/Account/Login" in loc:
            raise RuntimeError(f"Login failed for {username} (HTTP {pcode}, Location={loc})")

        dash_code, _, dash_loc = self.request("GET", "/Dashboard")
        if dash_code != 200:
            raise RuntimeError(f"Post-login GET /Dashboard returned HTTP {dash_code} (Location={dash_loc}); check HTTPS/cookie SecurePolicy.")

        dcode, dhtml_bytes, _ = self.request("GET", "/EvaluationBatch/1/Result")
        if dcode == 200:
            dm = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', dhtml_bytes.decode("utf-8", errors="replace"))
            if dm:
                self.antiforgery_token = dm.group(1)


def run_stage(
    clients: list[SessionClient],
    vus: int,
    duration_sec: int,
    flows: list[tuple[str, str, str]],
    stats: dict[str, FlowStats],
) -> None:
    stop_at = time.perf_counter() + duration_sec

    def worker(worker_idx: int) -> None:
        client = clients[worker_idx % len(clients)]
        step = worker_idx
        while time.perf_counter() < stop_at:
            flow_name, method, path = flows[step % len(flows)]
            step += 1
            t0 = time.perf_counter()
            status: int | None = None
            try:
                if method == "POST" and path.endswith("/AllocateOrder") and client.antiforgery_token:
                    payload = json.dumps({"totalDemand": 1000.0, "maxSupplierSharePercent": 60.0, "quantityStep": 0.01}).encode("utf-8")
                    status, _, _ = client.request(
                        "POST",
                        path,
                        body=payload,
                        headers={
                            "Content-Type": "application/json",
                            "RequestVerificationToken": client.antiforgery_token,
                        },
                    )
                else:
                    status, _, _ = client.request("GET", path)
            except Exception:
                status = None
            elapsed = (time.perf_counter() - t0) * 1000.0
            stats[flow_name].record(elapsed, status)

    with ThreadPoolExecutor(max_workers=vus) as pool:
        futures = [pool.submit(worker, idx) for idx in range(vus)]
        for f in futures:
            f.result()


def main() -> int:
    parser = argparse.ArgumentParser(description="DSS HTTP Load Test Harness")
    parser.add_argument("--base-url", required=True, help="Target base URL (e.g. http://127.0.0.1:5299)")
    parser.add_argument("--profile", choices=["smoke", "reference"], default="smoke")
    parser.add_argument("--duration-seconds", type=int, default=12, help="Smoke duration in seconds")
    parser.add_argument("--username", default="admin")
    parser.add_argument("--password", default="Admin@123456")
    parser.add_argument("--insecure", action="store_true", help="Skip TLS verification for self-signed local HTTPS test endpoints")
    parser.add_argument("--confirm-reference", action="store_true", help="Required flag to run the 40-minute reference profile")
    args = parser.parse_args()

    if args.profile == "reference" and not args.confirm_reference:
        print("REFUSED: --profile reference executes a 40-minute 25->50 VU staging soak and requires --confirm-reference.", file=sys.stderr)
        return 2

    # Authenticate 3 independent admin sessions so all 10 routes (including /AuditLog/Index) return strict HTTP 200
    # while remaining well below the 15 req/min LoginLimiter threshold.
    sessions: list[SessionClient] = []
    for _ in range(3):
        c = SessionClient(args.base_url, insecure=args.insecure)
        c.login(args.username, args.password)
        sessions.append(c)

    flows = [
        ("health_ready", "GET", "/health/ready"),
        ("dashboard", "GET", "/Dashboard"),
        ("batch_list", "GET", "/EvaluationBatch/Index"),
        ("scores", "GET", "/Evaluation/Index?batchId=1"),
        ("ahp", "GET", "/EvaluationBatch/1/AHP"),
        ("topsis", "GET", "/EvaluationBatch/1/TOPSIS"),
        ("decision_result", "GET", "/EvaluationBatch/1/Result"),
        ("lp_simulate", "POST", "/EvaluationBatch/1/Result/AllocateOrder"),
        ("reports", "GET", "/EvaluationBatch/1/Report"),
        ("audit_log", "GET", "/AuditLog/Index"),
    ]
    stats = {name: FlowStats() for name, _, _ in flows}

    print("=" * 78)
    print(f"DSS LOAD TEST ({args.profile.upper()}) -> {args.base_url}")
    print("=" * 78)

    if args.profile == "smoke":
        run_stage(sessions, vus=6, duration_sec=args.duration_seconds, flows=flows, stats=stats)
    else:
        print("[Stage 1/2] 25 VUs x 1800s (30 minutes)...")
        run_stage(sessions, vus=25, duration_sec=1800, flows=flows, stats=stats)
        print("[Stage 2/2] 50 VUs x 600s (10 minutes)...")
        run_stage(sessions, vus=50, duration_sec=600, flows=flows, stats=stats)

    total_reqs = 0
    total_non200 = 0
    total_5xx = 0
    total_net = 0
    any_p95_exceeded = False

    print(f"{'Flow':<18} {'Reqs':>6} {'200':>6} {'3xx':>5} {'4xx':>5} {'5xx':>5} {'Net':>5} {'p50(ms)':>9} {'p95(ms)':>9} {'Max(ms)':>9}")
    print("-" * 86)
    for name, st in stats.items():
        reqs = len(st.latencies_ms)
        total_reqs += reqs
        total_5xx += st.err_5xx
        total_net += st.net_err
        total_non200 += (reqs - st.ok_count)
        p50 = percentile(st.latencies_ms, 0.50)
        p95 = percentile(st.latencies_ms, 0.95)
        mx = max(st.latencies_ms) if st.latencies_ms else 0.0
        if p95 >= 2000.0:
            any_p95_exceeded = True
        print(f"{name:<18} {reqs:>6} {st.ok_count:>6} {st.err_redirect_or_auth:>5} {st.err_4xx:>5} {st.err_5xx:>5} {st.net_err:>5} {p50:>9.1f} {p95:>9.1f} {mx:>9.1f}")

    err_rate = ((total_5xx + total_net) / total_reqs * 100.0) if total_reqs > 0 else 100.0
    print("-" * 86)
    print(f"Total requests: {total_reqs}, Non-200: {total_non200}, 5xx+Net errors: {total_5xx + total_net} ({err_rate:.3f}%), Target: p95 < 2000ms & 5xx < 0.5%")

    if total_reqs == 0 or err_rate >= 0.5 or any_p95_exceeded or total_non200 > 0:
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
