#!/usr/bin/env python3
"""Runs the browser backend's test host in headless Chrome for Testing and reports each test.

The host (tests/BrowserTests) is a browser-wasm app. This script serves its published wwwroot together with the npm assets the build embedded
(`assets.zip` from the elements library's owr-npm folder), opens it in Chrome through chromedriver, waits for the tests to leave their results in
`globalThis.__owrResults`, and fails on any console error, uncaught error or unhandled promise rejection the page reports.

  run.py --app <publish>/wwwroot --assets <obj>/BrowserTests.Elements/<config>/owr-npm/assets.zip \
         (--chrome <chrome> --driver <chromedriver> | --fetched "<fetch-chrome.sh output>") --out <work dir> [--timeout 180] [--no-sandbox]

Only the Python standard library is used. Exit code 0 when every test passed and the page reported no error.
"""
import argparse
import functools
import http.server
import json
import os
import shutil
import socket
import subprocess
import sys
import threading
import time
import urllib.request
import zipfile

FLAGS = [
    "--headless=new", "--no-first-run", "--no-default-browser-check", "--disable-gpu", "--disable-dev-shm-usage",
    "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-extensions",
    "--disable-default-apps", "--disable-breakpad", "--mute-audio", "--lang=en-US", "--hide-scrollbars",
    "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows",
    "--proxy-server=http://127.0.0.1:9", "--proxy-bypass-list=127.0.0.1", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
]

# Installed before any page script runs: everything the page reports as an error ends up in one list the driver reads.
HOOK = """
window.__owrErrors = [];
window.addEventListener('error', e => window.__owrErrors.push('uncaught: ' + e.message + ' @ ' + e.filename + ':' + e.lineno));
window.addEventListener('unhandledrejection', e => window.__owrErrors.push('unhandled rejection: ' + (e.reason && (e.reason.stack || e.reason.message) || e.reason)));
const __ce = console.error.bind(console);
console.error = (...a) => { window.__owrErrors.push('console.error: ' + a.map(String).join(' ')); __ce(...a); };
"""


def safe_extract(archive, dest):
    """Extracts a zip, refusing absolute paths and parent references."""
    root = os.path.realpath(dest)
    with zipfile.ZipFile(archive) as z:
        for info in z.infolist():
            target = os.path.realpath(os.path.join(root, info.filename))
            if not target.startswith(root + os.sep) and target != root:
                raise SystemExit("archive entry escapes the target: " + info.filename)
        z.extractall(root)


def stage_site(app, assets, out):
    site = os.path.join(out, "site")
    if os.path.isdir(site):
        shutil.rmtree(site)
    shutil.copytree(app, site)
    if assets and not os.path.exists(os.path.join(site, "_npm", "importmap.json")):
        # An app that does not serve _npm/ itself: unpack the archive and put the import map into the page.
        safe_extract(assets, site)
        with open(os.path.join(site, "_npm", "importmap.json"), encoding="utf-8") as f:
            importmap = f.read()
        index = os.path.join(site, "index.html")
        with open(index, encoding="utf-8") as f:
            html = f.read()
        html = html.replace("<!--IMPORTMAP-->", '<script type="importmap">' + importmap + "</script>")
        with open(index, "w", encoding="utf-8") as f:
            f.write(html)
    return site


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Quiet(http.server.SimpleHTTPRequestHandler):
    extensions_map = {**http.server.SimpleHTTPRequestHandler.extensions_map, ".wasm": "application/wasm", ".js": "text/javascript", ".mjs": "text/javascript", ".json": "application/json"}

    def log_message(self, fmt, *args):
        pass


class Driver:
    def __init__(self, base):
        self.base = base
        self.session = None

    def call(self, method, path, body=None):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method=method, headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=120) as r:
            return json.loads(r.read().decode() or "{}").get("value")

    def sess(self, method, path, body=None):
        return self.call(method, "/session/" + self.session + path, body)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--app", required=True)
    ap.add_argument("--assets", help="assets.zip of the npm step, for an app that does not serve its own _npm/ folder")
    ap.add_argument("--chrome")
    ap.add_argument("--driver")
    ap.add_argument("--fetched", help="the line tools/Oracle/fetch/fetch-chrome.sh prints: <chrome> <chromedriver>")
    ap.add_argument("--out", required=True)
    ap.add_argument("--timeout", type=int, default=180)
    ap.add_argument("--no-sandbox", action="store_true")
    args = ap.parse_args()
    if args.fetched:
        args.chrome, args.driver = args.fetched.split()
    if not (args.chrome and args.driver):
        ap.error("give --chrome and --driver, or --fetched")
    os.makedirs(args.out, exist_ok=True)
    site = stage_site(args.app, args.assets, args.out)

    handler = functools.partial(Quiet, directory=site)
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:%d/index.html" % server.server_address[1]

    env = {k: v for k, v in os.environ.items() if k not in ("DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS", "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP")}
    port = free_port()
    driver_log = os.path.join(args.out, "chromedriver.log")
    proc = subprocess.Popen([args.driver, "--port=%d" % port, "--allowed-ips=127.0.0.1", "--log-path=" + driver_log], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    with open(os.path.join(args.out, "chromedriver.pid"), "w") as f:
        f.write(str(proc.pid))
    d = Driver("http://127.0.0.1:%d" % port)
    failed = True
    try:
        for _ in range(100):
            try:
                d.call("GET", "/status")
                break
            except OSError:
                time.sleep(0.1)
        chrome_args = FLAGS + ["--user-data-dir=" + os.path.join(args.out, "profile")]
        if args.no_sandbox:
            chrome_args.append("--no-sandbox")
        caps = {"capabilities": {"alwaysMatch": {"browserName": "chrome", "goog:chromeOptions": {"binary": args.chrome, "args": chrome_args}, "goog:loggingPrefs": {"browser": "ALL"}}}}
        created = d.call("POST", "/session", caps)
        d.session = created["sessionId"]
        d.sess("POST", "/goog/cdp/execute", {"cmd": "Page.addScriptToEvaluateOnNewDocument", "params": {"source": HOOK}})
        d.sess("POST", "/url", {"url": url})
        results = None
        deadline = time.time() + args.timeout
        while time.time() < deadline:
            results = d.sess("POST", "/execute/sync", {"script": "return window.__owrResults || null;", "args": []})
            if results:
                break
            time.sleep(0.5)
        errors = d.sess("POST", "/execute/sync", {"script": "return window.__owrErrors || [];", "args": []}) or []
        try:
            logs = d.sess("POST", "/se/log", {"type": "browser"}) or []
        except Exception:
            logs = []
        severe = [e["message"] for e in logs if e.get("level") == "SEVERE" and "favicon" not in e.get("message", "")]
        with open(os.path.join(args.out, "browser-log.json"), "w") as f:
            json.dump(logs, f, indent=1)
        if not results:
            print("TIMEOUT: the tests did not finish in %d s" % args.timeout)
            for e in errors + severe:
                print("  page error:", e)
            return 2
        tests = json.loads(results)
        for t in tests:
            print("%-4s %s" % ("PASS" if t["outcome"] == "pass" else "FAIL", t["name"]))
            if t["outcome"] != "pass":
                for line in t["message"].splitlines()[:12]:
                    print("       " + line)
        passed = sum(1 for t in tests if t["outcome"] == "pass")
        print("%d passed, %d failed" % (passed, len(tests) - passed))
        for e in errors + severe:
            print("page error:", e)
        with open(os.path.join(args.out, "results.json"), "w") as f:
            json.dump({"tests": tests, "errors": errors + severe}, f, indent=1)
        failed = passed != len(tests) or bool(errors) or bool(severe)
        return 1 if failed else 0
    finally:
        try:
            if d.session:
                d.call("DELETE", "/session/" + d.session)
        except Exception:
            pass
        proc.terminate()
        server.shutdown()


if __name__ == "__main__":
    sys.exit(main())
