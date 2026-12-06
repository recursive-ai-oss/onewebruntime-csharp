#!/usr/bin/env python3
"""Runs the browser backend's test host in headless Chrome for Testing and reports each test.

The host (tests/BrowserTests) is a browser-wasm app. This script serves its published wwwroot together with the npm assets the build embedded
(`assets.zip` from the elements library's owr-npm folder), opens it in Chrome through chromedriver, waits for the tests to leave their results in
`globalThis.__owrResults`, and fails on any console error, uncaught error or unhandled promise rejection the page reports.

  run.py --app <publish>/wwwroot --assets <obj>/BrowserTests.Elements/<config>/owr-npm/assets.zip \
         (--chrome <chrome> --driver <chromedriver> | --fetched "<fetch-chrome.sh output>") --out <work dir> [--timeout 180] [--no-sandbox]

With --corpus-obj <artifacts obj folder> the corpus entries run too: for each entry the script serves that sample's npm modules at /_npm/ and its own
files at /app/ (from the sample's Elements library build: owr-npm/assets.zip and owr-npm/app-assets), lists the entry's shared tests with
?sample=<key>, and runs each in a fresh page (?sample=<key>&test=<n>) with the viewport the native window has. --samples a,b limits the entries;
--only-corpus skips the platform tests.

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
import urllib.parse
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
// Typing and Tab go through the browser's own input pipeline: the driver in the page queues the key events and the runner sends them (a trusted key event
// fires keydown, keypress, beforeinput, input and keyup, makes a user edit of the field, and moves focus the way a user's Tab does).
window.__owrInputChannel = true;
window.__owrInputQueue = [];
window.__owrInputDone = 0;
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


# The corpus entries: the Elements library whose build output the entry is served from, and the viewport of the native window it replaces.
CORPUS = {
    "react": ("ReactApp.Elements", 720, 1500),
    "vue": ("VueApp.Elements", 720, 1700),
    "svelte": ("SvelteApp.Elements", 720, 1500),
    "solid": ("SolidApp.Elements", 720, 1500),
    "router": ("RouterApp.Elements", 720, 1500),
    "shoelace": ("ShoelaceApp.Elements", 900, 1500),
    "material": ("MaterialApp.Elements", 900, 1100),
    "chart": ("ChartApp.Elements", 720, 1500),
    "d3": ("D3App.Elements", 720, 840),
    "utilities": ("UtilitiesApp.Elements", 720, 900),
    "editor": ("EditorApp.Elements", 800, 760),
}


def stage_corpus(obj, key, out):
    """Unpacks the sample's npm archive under <out>/corpus/<key>/ and returns (the folder holding _npm/, the folder holding app/)."""
    project = CORPUS[key][0]
    base = None
    for config in ("release", "debug"):
        candidate = os.path.join(obj, project, config + "_net10.0-browser", "owr-npm")
        if os.path.exists(os.path.join(candidate, "assets.zip")):
            base = candidate
            break
    if base is None:
        raise SystemExit("no browser build of %s under %s (build samples/%s for net10.0-browser first)" % (project, obj, project.replace(".", "/")))
    root = os.path.join(out, "corpus", key)
    if os.path.isdir(root):
        shutil.rmtree(root)
    os.makedirs(root)
    safe_extract(os.path.join(base, "assets.zip"), root)
    with open(os.path.join(root, "_npm", "importmap.json"), encoding="utf-8") as f:
        importmap = f.read()
    # The page loads this classic script before its first module script; an import map cannot be loaded from a file, only written into the page.
    with open(os.path.join(root, "_npm", "importmap.js"), "w", encoding="utf-8") as f:
        f.write("(function () { var s = document.createElement('script'); s.type = 'importmap'; s.textContent = JSON.stringify(" + importmap.strip() + "); document.head.appendChild(s); })();\n")
    return root, os.path.join(base, "app-assets")


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Quiet(http.server.SimpleHTTPRequestHandler):
    # URL prefix -> folder, for the corpus entry being run (the sample's /_npm/ and /app/).
    overrides = {}

    extensions_map = {**http.server.SimpleHTTPRequestHandler.extensions_map, ".wasm": "application/wasm", ".js": "text/javascript", ".mjs": "text/javascript", ".json": "application/json", ".svelte": "text/javascript", ".csv": "text/csv"}

    def log_message(self, fmt, *args):
        pass

    def end_headers(self):
        # The same URL (/_npm/importmap.js, /app/main.js) is a different file for each corpus entry; the browser must not reuse one entry's.
        self.send_header("Cache-Control", "no-store")
        super().end_headers()

    def translate_path(self, path):
        clean = urllib.parse.urlsplit(path).path
        for prefix, directory in self.overrides.items():
            if clean.startswith(prefix):
                root = os.path.realpath(directory)
                target = os.path.realpath(os.path.join(root, urllib.parse.unquote(clean[len(prefix):])))
                return target if target == root or target.startswith(root + os.sep) else os.path.join(root, "forbidden")
        return super().translate_path(path)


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


def send_input(d, request):
    """Sends the key events the page queued to the browser's input pipeline, then tells the page they are done. Only Input commands are accepted."""
    for step in request.get("steps", []):
        if not str(step.get("cmd", "")).startswith("Input."):
            raise SystemExit("the page asked for a command that is not input: " + str(step.get("cmd")))
        d.sess("POST", "/goog/cdp/execute", {"cmd": step["cmd"], "params": step.get("params", {})})
    d.sess("POST", "/execute/sync", {"script": "window.__owrInputDone = arguments[0];", "args": [request["id"]]})


def run_page(d, url, timeout):
    """Opens a page and returns (the results the page published or None, the page's errors and severe log entries)."""
    d.sess("POST", "/url", {"url": url})
    results = None
    deadline = time.time() + timeout
    while time.time() < deadline:
        got = d.sess("POST", "/execute/sync", {"script": "return [window.__owrResults || null, (window.__owrInputQueue || []).shift() || null];", "args": []})
        results, request = got[0], got[1]
        if results:
            break
        if request:
            send_input(d, request)
        else:
            time.sleep(0.01)
    errors = d.sess("POST", "/execute/sync", {"script": "return window.__owrErrors || [];", "args": []}) or []
    try:
        logs = d.sess("POST", "/se/log", {"type": "browser"}) or []
    except Exception:
        logs = []
    severe = [e["message"] for e in logs if e.get("level") == "SEVERE" and "favicon" not in e.get("message", "")]
    return (json.loads(results) if results else None), errors + severe


def run_corpus(d, handler, args, site, base_url):
    """Runs every corpus entry's shared tests, each in a fresh page. Returns True when any failed or any page reported an error."""
    keys = [k for k in (args.samples.split(",") if args.samples else CORPUS) if k]
    failed = False
    summary = {}
    for key in keys:
        if key not in CORPUS:
            raise SystemExit("unknown corpus entry: " + key)
        npm_root, app_assets = stage_corpus(args.corpus_obj, key, args.out)
        handler.overrides = {"/_npm/": os.path.join(npm_root, "_npm"), "/app/": os.path.join(app_assets, "app")}
        width, height = CORPUS[key][1], CORPUS[key][2]
        # A page in a headless window is not focused; without this focus() and blur() fire no events, so a field never reports its blur.
        d.sess("POST", "/goog/cdp/execute", {"cmd": "Emulation.setFocusEmulationEnabled", "params": {"enabled": True}})
        # The engine's clock zone is UTC, so a test that formats a date reads the same day in both backends.
        d.sess("POST", "/goog/cdp/execute", {"cmd": "Emulation.setTimezoneOverride", "params": {"timezoneId": "UTC"}})
        d.sess("POST", "/goog/cdp/execute", {"cmd": "Emulation.setDeviceMetricsOverride", "params": {"width": width, "height": height, "deviceScaleFactor": 1, "mobile": False}})
        listed, errors = run_page(d, base_url + "?sample=" + key, args.timeout)
        if not listed:
            print("FAIL %s: the entry did not list its tests in %d s" % (key, args.timeout))
            for e in errors:
                print("  page error:", e)
            failed = True
            continue
        for entry in listed:
            index = entry["name"].split(" ", 1)[0]
            outcome, page_errors = run_page(d, base_url + "?sample=%s&test=%s" % (key, index), args.timeout)
            if not outcome:
                print("TIMEOUT %s" % entry["name"])
                for e in page_errors:
                    print("  page error:", e)
                failed = True
                continue
            for t in outcome:
                # A case may name the one page error it provokes on purpose (an error boundary's report); anything else still fails it.
                allow = t.get("allow")
                page_errors = [e for e in page_errors if not (allow and allow in e)]
                ok = t["outcome"] == "pass" and not page_errors
                print("%-4s %s" % ("PASS" if ok else "FAIL", t["name"]))
                if t["outcome"] != "pass":
                    for line in t["message"].splitlines()[:14]:
                        print("       " + line)
                for e in page_errors:
                    print("       page error:", e)
                summary[t["name"]] = "pass" if ok else "fail"
                failed = failed or not ok
    handler.overrides = {}
    with open(os.path.join(args.out, "corpus-results.json"), "w") as f:
        json.dump(summary, f, indent=1)
    print("corpus: %d passed, %d failed" % (sum(1 for v in summary.values() if v == "pass"), sum(1 for v in summary.values() if v != "pass")))
    return failed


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
    ap.add_argument("--corpus-obj", help="the artifacts obj folder holding the corpus Elements libraries' browser builds; runs the corpus entries")
    ap.add_argument("--samples", help="comma separated corpus entries to run (default all)")
    ap.add_argument("--only-corpus", action="store_true", help="skip the platform tests")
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
        corpus_failed = False
        if args.corpus_obj:
            corpus_failed = run_corpus(d, Quiet, args, site, url)
            if args.only_corpus:
                return 1 if corpus_failed else 0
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
        failed = passed != len(tests) or bool(errors) or bool(severe) or corpus_failed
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
