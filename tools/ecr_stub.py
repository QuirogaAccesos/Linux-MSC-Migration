#!/usr/bin/env python3
"""Stand-in for a Verizon (Evertec ECR) payment terminal, for automated tests of the Verizon
drivers without a real terminal or card.

  ecr_stub.py                                   # http://127.0.0.1:2030/
  ecr_stub.py --port 12030 --log /tmp/lmm-run/ecr.jsonl --scenarios scenarios.json
  ecr_stub.py compare a.jsonl b.jsonl           # compare the requests two drivers sent

Endpoints, as the certified driver uses them: POST /logon, /sale, /status and /settle with a
JSON body and an api_key header, JSON replies with approval_code ("00" ok, "ST" still working,
"ZY" for rejections, which response_message tells apart).

What the stub enforces, like the terminal:
  - one ECR client: a logon makes every earlier session_id invalid
    ("INVALID SESSION ID."; a request without one gets "NOT LOGGED ON.")
  - required fields ("MISSING REQUEST FIELDS."), a sale with amounts.tip
    ("TIP DISABLED CALL PROVIDER."), a reference already used since the last settle
    ("INVALID REFERENCE NUM ALREADY IN USE."; an empty reference is accepted)
  - one sale at a time; /status is a long poll that answers "ST" every --status-every seconds
    while a sale runs (the real terminal takes 16 to 19 s), or the final code if the sale ends
    meanwhile, and a plain-text HTTP 500 when no sale is running
  - /settle closes the batch ("NO TRANSACTIONS." when it is empty) and frees the references
  - --api-key, if given, must match the header (HTTP 401 otherwise); the header value is never
    logged

Sale outcome: the next entry of the "sale" list in the scenarios file (re-read on every
request; the last entry repeats), else by amount: 5.00 declined, 6.00 must_settle,
7.00 silent, 8.00 ath_movil, 9.00 stale_session (once; the driver's retry is approved),
10.00 http_error, anything else approved.
A scenario is a name or an object {"result": name, "seconds": n, "message": text}:
  approved      approved after "seconds" (default 3), with HTML customer and merchant copies
  ath_movil     approved, card_bin_type ATH_MOVIL
  declined      ZY "DECLINED." (or "message")
  must_settle   ZY "MUST SETTLE."
  stale_session drops every session first, so the sale gets "INVALID SESSION ID."
  silent        the sale and /status give no answer for "seconds" (default 120), then the
                connection is closed without a reply
  http_error    HTTP 500 with a plain-text body
The "settle" list works the same way: auto (default: approved, or NO TRANSACTIONS. for an
empty batch), approved, empty, error, stale_session, silent.
"""

import argparse
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

AMOUNT_RULES = {
    "5.00": "declined",
    "6.00": "must_settle",
    "7.00": "silent",
    "8.00": "ath_movil",
    "9.00": "stale_session",
    "10.00": "http_error",
}

REQUIRED = {
    "logon": ["terminal_id", "station_number", "cashier_id", "reference"],
    "sale": ["terminal_id", "station_number", "cashier_id", "reference", "last_reference",
             "amounts", "receipt_output", "session_id"],
    "status": ["terminal_id", "station_number", "cashier_id", "session_id"],
    "settle": ["terminal_id", "station_number", "cashier_id", "reference", "session_id",
               "receipt_output"],
}

RECEIPT_STYLE = "<style>td{font-family:monospace;font-size:12px}</style>"


class Terminal:
    def __init__(self, args):
        self.args = args
        self.lock = threading.Lock()
        self.sessions = set()
        self.session_counter = 0
        self.references = set()
        self.batch = 1
        self.batch_count = 0
        self.trace = 0
        self.invoice = 0
        self.calls = {"sale": 0, "settle": 0}
        self.last_sale = None
        self.sale_running = False
        self.sale_done = threading.Condition(self.lock)
        self.last_final = None
        self.silent_until = 0.0

    # scenarios

    def next_scenario(self, kind, total=None):
        n = self.calls[kind]
        self.calls[kind] = n + 1
        listed = None
        if self.args.scenarios:
            try:
                with open(self.args.scenarios, encoding="utf-8-sig") as fh:
                    listed = json.load(fh).get(kind)
            except Exception as e:
                print("cannot read %s: %s" % (self.args.scenarios, e), file=sys.stderr)
        if listed:
            entry = listed[min(n, len(listed) - 1)] if isinstance(listed, list) else listed
        elif kind == "sale":
            entry = AMOUNT_RULES.get(total, "approved")
            # another program's logon happens once: the driver's retry after it goes through
            if entry == "stale_session" and self.last_sale == "stale_session":
                entry = "approved"
        else:
            entry = "auto"
        if isinstance(entry, str):
            entry = {"result": entry}
        if kind == "sale":
            self.last_sale = entry.get("result", "approved")
        return entry

    # replies

    def check_session(self, body):
        sid = body.get("session_id")
        if not sid:
            return reject("NOT LOGGED ON.")
        if sid not in self.sessions:
            return reject("INVALID SESSION ID.")
        return None

    def logon(self, body):
        if self.args.terminal_id and body.get("terminal_id") != self.args.terminal_id:
            return 200, reject("INVALID TERMINAL ID.")
        with self.lock:
            self.session_counter += 1
            sid = "%08d" % (40000000 + self.session_counter)
            self.sessions = {sid}
        return 200, {"approval_code": "00", "response_message": "APPROVED.", "session_id": sid,
                     "terminal_id": body.get("terminal_id"), "reference": body.get("reference")}

    def sale(self, body):
        total = str((body.get("amounts") or {}).get("total", ""))
        with self.lock:
            scenario = self.next_scenario("sale", total)
            result = scenario.get("result", "approved")
            if result == "stale_session":
                self.sessions = set()
            bad = self.check_session(body)
            if bad:
                return 200, bad
            if "tip" in (body.get("amounts") or {}):
                return 200, reject("TIP DISABLED CALL PROVIDER.")
            ref = body.get("reference", "")
            if ref and ref in self.references:
                return 200, reject("INVALID REFERENCE NUM ALREADY IN USE.")
            if self.sale_running:
                return 200, reject("TERMINAL BUSY.")
            if result == "silent":
                seconds = float(scenario.get("seconds", 120))
                self.silent_until = time.time() + seconds
                return None, seconds
            if result == "http_error":
                return 500, "Internal Server Error"
            if ref:
                self.references.add(ref)
            self.sale_running = True
            self.last_final = None

        seconds = float(scenario.get("seconds", 3 if result in ("approved", "ath_movil") else 1))
        time.sleep(seconds)

        if result in ("approved", "ath_movil"):
            reply = self.approved(body, result == "ath_movil")
        elif result == "must_settle":
            reply = reject(scenario.get("message", "MUST SETTLE."))
        else:
            reply = reject(scenario.get("message", "DECLINED."))
        with self.lock:
            self.sale_running = False
            self.last_final = reply["approval_code"]
            self.sale_done.notify_all()
        return 200, reply

    def approved(self, body, ath):
        with self.lock:
            self.trace += 1
            self.invoice += 1
            self.batch_count += 1
            trace, invoice, batch = "%06d" % self.trace, "%06d" % self.invoice, str(self.batch)
        amounts = dict(body.get("amounts") or {})
        now = time.localtime()
        card = "ATH_MOVIL" if ath else "VISA"
        pan = "" if ath else "0011"
        reply = {
            "approval_code": "00",
            "response_message": "APPROVED.",
            "terminal_id": body.get("terminal_id"),
            "station_number": body.get("station_number"),
            "cashier_id": body.get("cashier_id"),
            "session_id": body.get("session_id"),
            "reference": body.get("reference"),
            "trace_number": trace,
            "invoice_number": invoice,
            "batch_number": batch,
            "merchant_id": "000123456789",
            "payment_host": "EVERTEC",
            "authorization_code": "STB%03d" % (int(trace) % 1000),
            "card_bin_type": card,
            "pan_card_number": pan,
            "entry_type": "CTLS",
            "card_acceptor_id": "NONE",
            "signature_indicator": "N",
            "transaction_date": time.strftime("%m%d%Y", now),
            "transaction_time": time.strftime("%H%M%S", now),
            "amounts": amounts,
            "ivu": {"control_line1": "CONTROL: STUB%06d" % self.trace, "control_line2": "IVU LOTO: N/A"},
        }
        if not ath:
            reply["emv_data"] = {"50": "VISA CREDIT", "84": "A0000000031010", "9F26": "0123456789ABCDEF",
                                 "9F37": "01020304", "95": "0000000000", "9B": "0000"}
        if body.get("receipt_output", "").lower() == "html":
            reply["receipt_output"] = {
                "customer": receipt_html(reply, "*** CUSTOMER COPY ***"),
                "merchant": receipt_html(reply, "*** MERCHANT COPY ***", merchant=True),
            }
        return reply

    def status(self, body):
        with self.lock:
            bad = self.check_session(body)
            if bad:
                return 200, bad
            if time.time() < self.silent_until:
                return None, self.silent_until - time.time()
            if not self.sale_running:
                return 500, "No transaction in progress"
            self.sale_done.wait(self.args.status_every)
            if self.sale_running:
                return 200, {"approval_code": "ST", "response_message": "TAP INSERT OR SWIPE CARD."}
            return 200, {"approval_code": self.last_final or "00", "response_message": "TRANSACTION COMPLETE."}

    def settle(self, body):
        with self.lock:
            scenario = self.next_scenario("settle")
            result = scenario.get("result", "auto")
            if result == "stale_session":
                self.sessions = set()
            bad = self.check_session(body)
            if bad:
                return 200, bad
            if result == "silent":
                return None, float(scenario.get("seconds", 120))
            if result == "error":
                return 200, reject(scenario.get("message", "SETTLE FAILED."))
            if result == "empty" or (result == "auto" and self.batch_count == 0):
                self.references = set()
                return 200, reject("NO TRANSACTIONS.")
            count = self.batch_count
            self.batch += 1
            self.batch_count = 0
            self.references = set()
        return 200, {"approval_code": "00", "response_message": "APPROVED.", "batch_count": str(count)}


def reject(message):
    return {"approval_code": "ZY", "response_message": message}


def receipt_html(r, footer, merchant=False):
    rows = [
        ["STUB TERMINAL"], ["SALE"],
        ["HOST:", r["payment_host"], "BATCH:", r["batch_number"].zfill(6)],
        ["TERMINAL ID:", "****" + (r["terminal_id"] or "")[-4:]],
        [r["card_bin_type"], "*" * 13 + r["pan_card_number"]],
        ["ENTRY:", r["entry_type"]],
        ["AUTH.CODE:", r["authorization_code"]], ["INVOICE:", r["invoice_number"]],
        ["TRACE:", r["trace_number"]], ["REFERENCE:", (r["reference"] or "").zfill(6)],
        ["AMOUNT:", "$", r["amounts"].get("base_state_tax", "0.00")],
        ["STATE TAX:", "$", r["amounts"].get("state_tax", "0.00")],
        ["MUNICIPAL TAX:", "$", r["amounts"].get("city_tax", "0.00")],
        ["TOTAL:", "$", r["amounts"].get("total", "0.00")],
        [], [r["ivu"]["control_line1"]], [r["ivu"]["control_line2"]],
    ]
    if merchant:
        rows += [[], ["X____________________"], ["CARDHOLDER WILL PAY CARD ISSUER ABOVE AMOUNT"],
                 ["PURSUANT TO CARDHOLDER AGREEMENT"]]
    rows += [[footer]]
    cells = "".join("<tr>%s</tr>" % "".join("<td>%s</td>" % c for c in row) for row in rows)
    return "<html><head>%s</head><body><img src='ath_logo.png'><table>%s</table></body></html>" % (RECEIPT_STYLE, cells)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def do_POST(self):
        start = time.time()
        length = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(length).decode("utf-8", "replace") if length else ""
        endpoint = self.path.split("?")[0].strip("/")
        terminal = self.server.terminal
        key = self.headers.get("api_key")
        try:
            body = json.loads(raw) if raw else {}
        except ValueError:
            body = None

        if terminal.args.api_key and key != terminal.args.api_key:
            status, reply = 401, {"approval_code": "ZY", "response_message": "UNAUTHORIZED."}
        elif endpoint not in REQUIRED:
            status, reply = 404, "Not Found"
        elif not isinstance(body, dict):
            status, reply = 400, "Bad Request"
        elif [f for f in REQUIRED[endpoint] if f not in body]:
            status, reply = 200, reject("MISSING REQUEST FIELDS.")
        else:
            status, reply = getattr(terminal, endpoint)(body)

        if status is None:
            time.sleep(reply)
            self.write_log(endpoint, body, "api_key" in self.headers, None, "no reply", start)
            self.close_connection = True
            return

        self.write_log(endpoint, body, "api_key" in self.headers, status, reply, start)
        if isinstance(reply, dict):
            data, ctype = json.dumps(reply).encode("utf-8"), "application/json"
        else:
            data, ctype = reply.encode("utf-8"), "text/plain"
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def write_log(self, endpoint, body, has_key, status, reply, start):
        entry = {"time": time.strftime("%Y-%m-%dT%H:%M:%S"), "endpoint": endpoint, "api_key": has_key,
                 "request": body, "status": status, "response": reply,
                 "seconds": round(time.time() - start, 2)}
        line = json.dumps(entry, ensure_ascii=False)
        with self.server.log_lock:
            if self.server.log:
                with open(self.server.log, "a", encoding="utf-8") as fh:
                    fh.write(line + "\n")
            if not self.server.quiet:
                print(line, flush=True)

    def log_message(self, fmt, *args):
        pass


def load(path):
    with open(path, encoding="utf-8") as fh:
        return [json.loads(line) for line in fh if line.strip()]


def compare(a, b, ignore):
    """Compare the requests of two logs, /status polls apart (their number depends on timing).
    session_id and the fields in ignore are masked."""
    def norm(entries):
        out = []
        for e in entries:
            body = dict(e["request"] or {})
            for f in ["session_id"] + ignore:
                if f in body:
                    body[f] = "*"
            out.append((e["endpoint"], json.dumps(body, sort_keys=True)))
        return out

    ra, rb = norm(load(a)), norm(load(b))
    main_a = [x for x in ra if x[0] != "status"]
    main_b = [x for x in rb if x[0] != "status"]
    differences = 0
    for i in range(max(len(main_a), len(main_b))):
        x = main_a[i] if i < len(main_a) else None
        y = main_b[i] if i < len(main_b) else None
        if x != y:
            differences += 1
            print("request %d differs:\n  A %s\n  B %s" % (i + 1, x, y))
    status_a = {x[1] for x in ra if x[0] == "status"}
    status_b = {x[1] for x in rb if x[0] == "status"}
    if status_a != status_b:
        differences += 1
        print("status bodies differ:\n  A %s\n  B %s" % (sorted(status_a), sorted(status_b)))
    print("%d logon/sale/settle requests in A, %d in B, %d status polls in A, %d in B: %s"
          % (len(main_a), len(main_b), len(ra) - len(main_a), len(rb) - len(main_b),
             "SAME" if differences == 0 else "%d DIFFERENCES" % differences))
    return 1 if differences else 0


def main():
    if len(sys.argv) > 1 and sys.argv[1] == "compare":
        cp = argparse.ArgumentParser(prog="ecr_stub.py compare")
        cp.add_argument("a")
        cp.add_argument("b")
        cp.add_argument("--ignore", action="append", default=[], metavar="FIELD",
                        help="also mask this request field (for example reference)")
        a = cp.parse_args(sys.argv[2:])
        return compare(a.a, a.b, a.ignore)

    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--bind", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=2030)
    ap.add_argument("--log", help="append one JSON line per request to this file")
    ap.add_argument("--scenarios", help='JSON file: {"sale": [...], "settle": [...]}')
    ap.add_argument("--api-key", help="reject requests whose api_key header differs")
    ap.add_argument("--terminal-id", help="reject a logon for another terminal_id")
    ap.add_argument("--status-every", type=float, default=2.0,
                    help="seconds a /status long poll is held while a sale runs (default 2)")
    ap.add_argument("--quiet", action="store_true", help="do not print requests to stdout")
    args = ap.parse_args()

    server = ThreadingHTTPServer((args.bind, args.port), Handler)
    server.terminal = Terminal(args)
    server.log, server.quiet, server.log_lock = args.log, args.quiet, threading.Lock()
    print("ECR stub on http://%s:%d/" % (args.bind, args.port), flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
