"""
End-to-end test: starts a mock e-Boekhouden API, runs the MCP server over stdio and checks the protocol + API calls.
Usage: python3 tests/e2e_test.py <path-to-eboekhouden-mcp-binary-or-dll>
"""
import json, subprocess, sys, threading, os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, unquote

REQUESTS = []          # (method, path_with_query, headers, body)
STATE = {"sessions": 0, "fail_next_auth": False}


class Mock(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, obj=None):
        body = b"" if obj is None else json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _handle(self, method):
        length = int(self.headers.get("Content-Length") or 0)
        body = json.loads(self.rfile.read(length)) if length else None
        REQUESTS.append((method, self.path, dict(self.headers), body))
        path = urlparse(self.path).path

        if path == "/v1/session" and method == "POST":
            if body.get("accessToken") != "test-token":
                return self._send(401, {"type": "x", "code": "API_SESSION_004", "title": "Access token has expired.", "status": 401})
            STATE["sessions"] += 1
            return self._send(200, {"token": f"sess-{STATE['sessions']}", "expiresIn": 3600})
        if path == "/v1/session" and method == "DELETE":
            return self._send(204)

        if not (self.headers.get("Authorization") or "").startswith("sess-"):
            return self._send(401, {"code": "SECURITY_001", "title": "Unauthorized", "status": 401})
        if STATE["fail_next_auth"]:
            STATE["fail_next_auth"] = False
            return self._send(401, {"code": "SECURITY_001", "title": "Session expired", "status": 401})

        if path == "/v1/relation" and method == "GET":
            if "limit=2000" in self.path:
                return self._send(200, {"items": [{"id": 7, "code": "ANTH"}, {"id": 8, "code": "ACC", "name": "Accountant & Co"}], "count": 2})
            return self._send(200, {"items": [{"id": 1, "type": "B", "code": "ACME", "name": "Acme BV"}], "count": 1})
        if path == "/v1/relation" and method == "POST":
            return self._send(201, {"id": 42, "code": "R042"})
        if path == "/v1/ledger" and method == "GET":
            return self._send(200, {"items": [{"id": 45, "code": "4500", "description": "Abonnementen", "category": "VW"},
                                              {"id": 49, "code": "4900", "description": "Betalingsverschillen", "category": "VW"},
                                              {"id": 13, "code": "1300", "description": "Debiteuren", "category": "DEB"}], "count": 3})
        if path in ("/v1/ledger", "/v1/costcenter") and method == "POST":
            return self._send(201, {"id": 777})
        if path == "/v1/ledger/45/balance":
            return self._send(200, {"code": "4500", "type": "VW", "balance": 660.00})
        if path == "/v1/ledger/49/balance":
            return self._send(200, {"code": "4900", "type": "VW", "balance": 100.00})
        if path == "/v1/mutation" and method == "GET" and "type=" not in self.path and "range" in self.path:
            items = [{"id": i, "date": "2026-03-01"} for i in (101, 102, 103, 105)]
            return self._send(200, {"items": items, "count": 4})
        if path == "/v1/mutation" and method == "GET":
            if "type=1" in self.path and "range" in self.path:
                # one mutation outside the period to prove the local date check
                items = [{"id": i, "type": 1, "date": d, "amount": 0} for i, d in
                         [(101, "2026-02-01"), (102, "2026-03-01"), (103, "2026-05-01"), (104, "2025-12-31")]]
                return self._send(200, {"items": items, "count": len(items)})
            return self._send(200, {"items": [], "count": 0})
        if path.startswith("/v1/mutation/"):
            mid = int(path.rsplit("/", 1)[1])
            if mid == 105:
                return self._send(200, {"id": 105, "type": 7, "ledgerId": 49, "relationId": 8, "inExVat": "IN",
                                        "rows": [{"ledgerId": 13, "amount": 142.37, "vatAmount": 0}]})
            data = {101: (7, "IN", [(121.0, 21.0)]), 102: (7, "EX", [(50.0, 10.5), (10.0, 0)]),
                    103: (8, "IN", [(500.0, 0)]), 104: (8, "IN", [(9999.0, 0)])}[mid]
            return self._send(200, {"id": mid, "type": 1, "relationId": data[0], "inExVat": data[1],
                                    "rows": [{"ledgerId": 45, "amount": a, "vatAmount": v} for a, v in data[2]]})
        if path == "/v1/relation/7":
            return self._send(200, {"id": 7, "name": "Anthropic"})
        if path == "/v1/relation/8":
            return self._send(200, {"id": 8, "name": "Accountant & Co"})
        if path == "/v1/mutation" and method == "POST":
            if not body.get("rows"):
                return self._send(400, {"type": "validation", "title": "Validation failed", "status": 400,
                                        "errors": [{"propertyName": "rows", "code": "MUT_100", "message": "Rows are missing."}]})
            return self._send(201, {"id": 1001})
        if path == "/v1/ledger/5/balance":
            return self._send(200, {"code": "8000", "type": "VW", "balance": -1234.56})
        return self._send(404, {"code": "NOT_FOUND", "title": "Not found", "status": 404})

    def do_GET(self): self._handle("GET")
    def do_POST(self): self._handle("POST")
    def do_PATCH(self): self._handle("PATCH")
    def do_DELETE(self): self._handle("DELETE")


def run_session(cmd, env, messages):
    p = subprocess.run(cmd, input="\n".join(json.dumps(m) for m in messages) + "\n",
                       capture_output=True, text=True, env=env, timeout=60)
    out = [json.loads(l) for l in p.stdout.splitlines() if l.strip()]
    return {r["id"]: r for r in out if "id" in r}, p.stderr


def call(i, name, args):
    return {"jsonrpc": "2.0", "id": i, "method": "tools/call", "params": {"name": name, "arguments": args}}


def text(resp):
    return resp["result"]["content"][0]["text"]


def main():
    target = sys.argv[1]
    cmd = ["dotnet", target] if target.endswith(".dll") else [target]
    srv = ThreadingHTTPServer(("127.0.0.1", 0), Mock)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    base = f"http://127.0.0.1:{srv.server_port}"
    env = {**os.environ, "EBOEKHOUDEN_API_TOKEN": "test-token", "EBOEKHOUDEN_BASE_URL": base, "NO_PROXY": "127.0.0.1"}
    failures = []

    def check(cond, label):
        print(("PASS " if cond else "FAIL ") + label)
        if not cond: failures.append(label)

    init = {"jsonrpc": "2.0", "id": 0, "method": "initialize",
            "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "test", "version": "1"}}}
    inited = {"jsonrpc": "2.0", "method": "notifications/initialized"}

    # --- read-only mode -------------------------------------------------------
    STATE["fail_next_auth"] = False
    r, err = run_session(cmd, env, [
        init, inited,
        {"jsonrpc": "2.0", "id": 1, "method": "tools/list"},
        call(2, "list_relations", {"nameContains": "acme", "type": "B", "limit": 1}),
        call(3, "list_mutations", {"dateFrom": "2026-01-01", "dateTo": "2026-03-31", "type": 1}),
        call(4, "create_mutation", {"type": 1}),
        call(5, "get_ledger_balance", {"id": 5, "to": "31-12-2026"}),
        call(6, "get_ledger", {"id": 999}),
        {"jsonrpc": "2.0", "id": 7, "method": "ping"},
        {"jsonrpc": "2.0", "id": 8, "method": "resources/list"},
        call(9, "list_mutations", {"dateFrom": "2026-06-01"}),
        call(10, "totals_by_relation", {"kind": "costs", "dateFrom": "2026-01-01", "dateTo": "2026-12-31"}),
        call(11, "ledger_breakdown", {"dateFrom": "2026-01-01", "dateTo": "2026-12-31"}),
    ])
    check(r[0]["result"]["protocolVersion"] == "2025-06-18", "initialize negotiates protocol version")
    names = [t["name"] for t in r[1]["result"]["tools"]]
    check(len(names) == 16 and "create_mutation" not in names, f"read-only mode lists 16 tools ({len(names)})")
    check(all(t["annotations"]["readOnlyHint"] for t in r[1]["result"]["tools"]), "all read-only tools annotated readOnly")
    rel_get = [q for q in REQUESTS if q[0] == "GET" and q[1].startswith("/v1/relation?name")][-1]
    check(rel_get[1] == "/v1/relation?name[like]=%25acme%25&type=B&limit=1", f"relation query string: {rel_get[1]}")
    check(rel_get[2].get("Authorization") == "sess-1", "session token sent as raw Authorization header")
    # The real API's "count" is the page size, not the total: a full page (items == limit) must hint at a next page.
    check("Resultaten 1-1." in text(r[2]) and "offset=1" in text(r[2]), "full page hints at next offset")
    check("Geen resultaten." in text(r[9]) and "offset=" not in text(r[9]), "empty list has no paging hint")
    # The real API applies only one filter per parameter: date[gte] plus date[lte] is silently ignored,
    # so a closed period must be sent as one date[range] filter.
    mut_gets = [unquote(q[1]) for q in REQUESTS if q[0] == "GET" and q[1].startswith("/v1/mutation")]
    check("/v1/mutation?type=1&date[range]=2026-01-01,2026-03-31" in mut_gets, f"mutation date range filter: {mut_gets}")
    check("/v1/mutation?date[gte]=2026-06-01" in mut_gets, f"mutation open-ended date filter: {mut_gets}")
    check("error" in r[4] and "Unknown tool" in r[4]["error"]["message"], "write tool unavailable in read-only mode")
    check(r[5]["result"]["isError"] and "JJJJ-MM-DD" in text(r[5]), "invalid date rejected")
    check(r[6]["result"]["isError"] and "NOT_FOUND" in text(r[6]) and "404" in text(r[6]), "API error surfaced as tool error")
    check(r[7]["result"] == {}, "ping")
    check(r[8]["error"]["code"] == -32601, "unknown method -> -32601")
    rep = text(r[10])
    check(not r[10]["result"]["isError"], "totals_by_relation runs")
    check(rep.index("Accountant & Co") < rep.index("Anthropic"), "sorted high to low")
    check("€ 500,00" in rep and "€ 160,00" in rep, "excl. VAT per relation (IN and EX handled)")
    check("€ 660,00" in rep and "9.999" not in rep, "total excl. VAT; out-of-period mutation ignored")
    lb = text(r[11])
    check(not r[11]["result"]["isError"], "ledger_breakdown runs")
    check("4500 Abonnementen (id 45) — € 660,00 ✓" in lb, "per-ledger total reconciles with balance")
    check("ANTH (id 7) | 3 | € 160,00" in lb and "Accountant & Co (id 8) | 1 | € 500,00" in lb, "per-relation split, code as fallback name")
    check("4900 Betalingsverschillen (id 49) — € 142,37 ⚠ saldo e-Boekhouden € 100,00" in lb, "memorial main ledger counted; mismatch flagged")
    check("1300" not in lb, "non-VW ledgers excluded by default")
    check(STATE["sessions"] == 1, f"one session reused across calls ({STATE['sessions']})")
    check(any(q[0] == "DELETE" and q[1] == "/v1/session" for q in REQUESTS), "session ended on shutdown")

    # --- write mode + expired session ----------------------------------------
    REQUESTS.clear()
    STATE["fail_next_auth"] = True
    env_w = {**env, "EBOEKHOUDEN_ALLOW_WRITES": "true"}
    mutation = {"type": 1, "date": "2026-12-01", "ledgerId": 1600, "relationId": 42, "invoiceNumber": "INV-1",
                "inExVat": "IN", "description": "Claude Max", "sneaky": "x",
                "rows": [{"ledgerId": 4500, "amount": 108.9, "vatCode": "HOOG_INK_21", "description": "abonnement"}]}
    r, err = run_session(cmd, env_w, [
        init, inited,
        {"jsonrpc": "2.0", "id": 1, "method": "tools/list"},
        call(2, "create_mutation", {**mutation, "dryRun": True}),
    ])
    check(len(r[1]["result"]["tools"]) == 24, "write mode lists 24 tools")
    check("DRY RUN" in text(r[2]) and not any(q[0] == "POST" and q[1] == "/v1/mutation" for q in REQUESTS), "dry run sends nothing")

    STATE["fail_next_auth"] = False
    REQUESTS.clear()
    r2, _ = run_session(cmd, env_w, [init, inited,
        call(20, "create_ledger", {"code": "4110", "description": "AI-diensten", "category": "VW", "group": "0411", "dryRun": True}),
        call(21, "create_ledger", {"code": "4110", "description": "AI-diensten", "category": "VW", "group": "0411"}),
        call(22, "create_cost_center", {"description": "FOOTBALL", "active": True})])
    lpost = [q for q in REQUESTS if q[0] == "POST" and q[1] == "/v1/ledger"]
    check("DRY RUN" in text(r2[20]) and len(lpost) == 1, "create_ledger dry run sends nothing, real call sends once")
    check(lpost[0][3] == {"code": "4110", "description": "AI-diensten", "category": "VW", "group": "0411"}, "ledger body")
    check(any(q[1] == "/v1/costcenter" and q[3] == {"description": "FOOTBALL", "active": True} for q in REQUESTS), "cost center created")
    STATE["fail_next_auth"] = True
    sessions_before = STATE["sessions"]
    r, err = run_session(cmd, env_w, [init, inited, call(3, "create_mutation", mutation)])
    posts = [q for q in REQUESTS if q[0] == "POST" and q[1] == "/v1/mutation"]
    sessions_used = STATE["sessions"] - sessions_before
    r.update(run_session(cmd, env_w, [init, inited, call(4, "create_mutation", {**mutation, "rows": []})])[0])
    check(not r[3]["result"]["isError"] and "1001" in text(r[3]), "mutation created after re-session on 401")
    check(sessions_used == 2 and len(posts) == 2, "new session requested after 401")
    check("sneaky" not in posts[0][3] and "dryRun" not in posts[0][3], "unknown fields stripped from body")
    check(posts[0][3]["rows"][0]["vatCode"] == "HOOG_INK_21", "rows passed through")
    check(r[4]["result"]["isError"] and "MUT_100" in text(r[4]), "validation errors listed per field")

    srv.shutdown()
    print(f"\n{len(failures)} failure(s)")
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
