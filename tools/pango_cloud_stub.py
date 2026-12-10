#!/usr/bin/env python3
"""Local stand-in for the Pango cloud API, so automated runs of Entry and Exit never reach
the real one. Point PangoUrl at it (linux_build.py stage does this by default).

  pango_cloud_stub.py                              # http://127.0.0.1:8099/
  pango_cloud_stub.py --port 8099 --log /tmp/lmm-run/cloud.jsonl --responses scenario.json

Every POST is answered with JSON chosen by the last segment of its path (the endpoint name,
such as getWhitelist, chargePlate, chargePlateResult) and logged as one JSON line with the
time, the endpoint and the request body. Request headers are not logged.

The responses file is a JSON object from endpoint name to the body to return. A list is
answered in order, one entry per call, and its last entry repeats. The file is read again on
every request, so a test can change the scenario while the apps run. Endpoints not in the file
get the defaults below ({} for anything else).
"""

import argparse
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

DEFAULTS = {
    "getWhitelist": {"listCredentials": []},
    "forceWhiteListUpload": {"listCredentials": []},
}

lock = threading.Lock()
calls = {}


def load_responses(path):
    if not path:
        return {}
    try:
        with open(path, encoding="utf-8-sig") as fh:
            return json.load(fh)
    except Exception as e:
        print("cannot read %s: %s" % (path, e), file=sys.stderr)
        return {}


class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(length).decode("utf-8", "replace") if length else ""
        endpoint = self.path.split("?")[0].rstrip("/").rsplit("/", 1)[-1]
        try:
            body = json.loads(raw) if raw else None
        except ValueError:
            body = raw

        with lock:
            n = calls.get(endpoint, 0)
            calls[endpoint] = n + 1
            reply = load_responses(self.server.responses).get(endpoint, DEFAULTS.get(endpoint, {}))
            if isinstance(reply, list):
                reply = reply[min(n, len(reply) - 1)] if reply else {}
            entry = {"time": time.strftime("%Y-%m-%dT%H:%M:%S"), "endpoint": endpoint, "call": n + 1,
                     "request": body, "response": reply}
            line = json.dumps(entry, ensure_ascii=False)
            if self.server.log:
                with open(self.server.log, "a", encoding="utf-8") as fh:
                    fh.write(line + "\n")
            if not self.server.quiet:
                print(line, flush=True)

        data = json.dumps(reply).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    do_PUT = do_POST

    def log_message(self, fmt, *args):
        pass


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--bind", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8099)
    ap.add_argument("--log", help="append one JSON line per request to this file")
    ap.add_argument("--responses", help="JSON file: endpoint name -> response body (or list of bodies)")
    ap.add_argument("--quiet", action="store_true", help="do not print requests to stdout")
    args = ap.parse_args()

    server = ThreadingHTTPServer((args.bind, args.port), Handler)
    server.log, server.responses, server.quiet = args.log, args.responses, args.quiet
    print("Pango cloud stub on http://%s:%d/" % (args.bind, args.port), flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
