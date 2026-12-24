# Real pages against Chrome

`oracle sites` says how far the headless host is from Chrome for Testing on real pages with their scripts running. Each page is recorded
once from the live network, then both engines load the recorded bytes with the network off.

```sh
tools/Oracle/fetch/fetch-chrome.sh                     # the pinned browser
tools/Oracle/fetch/fetch-fonts.sh                      # and the font set, then fontconfig.sh into $ONEWEBRUNTIME_HOME/fonts.conf
dotnet build tools/Oracle -c Release
oracle sites record --list pages.tsv --jobs 4          # one line per page: id <TAB> address
oracle sites run --jobs 4                              # every recorded page; writes report.md and report.tsv
oracle sites run --only <id> --out /some/dir           # one page again, with its artifacts
oracle sites report --out /some/dir                    # rebuild the report from existing results
```

`--home` (default `$ONEWEBRUNTIME_HOME/sites`) holds `pages/<id>/` (the recording) and `runs/latest/`. The list of pages and the
recordings are not part of the repository: recordings are other people's content and stay on the machine that made them.

## Recording

`record --user-agent <string>` visits with that user agent instead of the browser's own; `live.json` keeps what each visit showed and whether a
script asked for the user agent. For a slow page, `tools/Oracle/profile-split.py` splits a `dotnet-trace` profile of `sites engine` by library,
and `owr.json` holds the time, flushes and rebuilds of each stage.

One visit per page, with a fresh profile and the browser's sandbox on. Only public pages: no accounts, no credentials. A page that answers
with an error status, a bot challenge or a wall gets a `refused.txt` and is left out; take another page rather than working around it.

## Loading

Both sides get a 1280 by 800 viewport, the same seeded `Math.random` and `crypto` values, a clock that starts at the time of the recording
and is virtual (10 seconds of page time), and no network. A request is matched by method, address and body, then with long digit runs in the
query ignored; anything else fails as a network error and is counted. Chrome reports a binary request body as text that cannot be read back;
such a request is matched without its body.

Our side's clock moves only when nothing is left to do, workers and frames included. Chrome's virtual time waits for fetches but not for
computation, so the harness also gives it the 10 seconds in ten slices and starts each one when the browser has stopped using the processor
(Linux only; at most 20 seconds of waiting a load, for a page that never rests). Without this, a page whose frame compiles something is read
before the result is shown.

Ours runs in a process of its own with a 120 second wall clock limit
and a 4 GiB heap, so a crash, a stack overflow or a hang is that page's result.

## What is compared

Each run writes, per page, `chrome.json`, `chrome2.json` (the same load again, the noise floor), `owr.json` and a PNG of each:

- whether the load finished, and uncaught errors and unhandled rejections Chrome does not have;
- the words of the rendered text;
- every element's box (tolerance max(1 px, 0.5%)) and main computed values, keyed by its path, open shadow roots included;
- the share of differing viewport pixels;
- requests the recording could not answer.

A page for which Chrome's first load gave nothing to compare with (it did not draw a frame in time) is reported as `no-chrome`, with no
figures (`nan` in `report.tsv`), and never matches.

`report.md` ranks errors and differing computed values by the number of pages affected, and names for each page the topmost element of
another width and the first element of another height whose children agree, which is usually where a layout difference starts.

A page matches when it loads, raises no new error, renders at least 98% of the words and places at least 95% of the boxes.
An error is not new when Chrome raises one at the same script and line, or one with the same type and message in the same script (an inline script
being part of its document); in the second case each of Chrome's errors accounts for one of ours at most. An error either of
Chrome's two loads raises counts as Chrome's; `report.md` says how many only the second load accounted for.
A script that runs longer than 15 s of wall time is stopped, and the page reports `timeout` instead of an error; on a busy machine, run it again.
