#!/bin/sh
# QuotaDesk: statusLine of Claude Code for macOS and Linux. The same job as claude-statusline.ps1 on
# Windows: Claude Code sends its status as JSON on the standard input; the "rate_limits" block (5 hours and 7 days,
# percentage used and renewal time) is left in claude-limits.json inside QuotaDesk's data folder, and one line is
# printed for Claude Code to show. Nothing else of the input is kept, and nothing is sent anywhere.
#
# In ~/.claude/settings.json:
#   "statusLine": { "type": "command", "command": "sh '/caminho/para/claude-statusline.sh'" }
#
# python3 is used when it is there; without it the same is done with sh and awk alone (no jq needed).

fallback='Claude | AI Usage Monitor'
input=$(cat)
system=$(uname -s 2>/dev/null)

# The same folder the app uses on each system (HostSystem.DataDirectory).
if [ "$system" = Darwin ]; then
  dir="$HOME/Library/Application Support/AIUsageMonitor"
else
  case "$XDG_DATA_HOME" in
    /*) dir="$XDG_DATA_HOME/AIUsageMonitor" ;;
    *) dir="$HOME/.local/share/AIUsageMonitor" ;;
  esac
fi

# On a Mac without the developer tools, /usr/bin/python3 is only Apple's stand-in, and calling it opens the
# system's "install the command line developer tools" window: once per answer of Claude Code. There python3 is used
# only when it is another one (Homebrew, python.org) or when the tools are installed ("xcode-select -p" answers 0 and
# opens nothing); otherwise the work goes straight to sh and awk below.
python=no
if command -v python3 >/dev/null 2>&1; then
  python=yes
  if [ "$system" = Darwin ] && [ "$(command -v python3)" = /usr/bin/python3 ] && ! xcode-select -p >/dev/null 2>&1; then
    python=no
  fi
fi

if [ "$python" = yes ]; then
  line=$(printf '%s' "$input" | QUOTADESK_DATA_DIR="$dir" python3 -c '
import json, os, sys
from datetime import datetime, timezone

FALLBACK = "Claude | AI Usage Monitor"

def main():
    data = json.loads(sys.stdin.read())
    limits = data.get("rate_limits") if isinstance(data, dict) else None
    if not isinstance(limits, dict):
        return FALLBACK
    folder = os.environ["QUOTADESK_DATA_DIR"]
    os.makedirs(folder, exist_ok=True)
    destination = os.path.join(folder, "claude-limits.json")
    now = datetime.now(timezone.utc)
    payload = {"captured_at": now.isoformat(), "rate_limits": {"five_hour": limits.get("five_hour"), "seven_day": limits.get("seven_day")}}
    # allow_nan: python would write NaN and Infinity, which are not JSON; then nothing is written.
    text = json.dumps(payload, separators=(",", ":"), allow_nan=False)
    # The same limits are not written again within 15 seconds: each write wakes QuotaDesk, which reads and repaints.
    # After that they are, so the time of the reading goes on being current.
    write = True
    try:
        with open(destination, encoding="utf-8") as f:
            old = f.read()
        mark = "\"rate_limits\":"
        at, old_at = text.find(mark), old.find(mark)
        if at > 0 and old_at > 0 and text[at:] == old[old_at:]:
            then = datetime.fromisoformat(json.loads(old)["captured_at"])
            if 0 <= (now - then).total_seconds() < 15:
                write = False
    except Exception:
        write = True
    if write:
        temporary = os.path.join(folder, "claude-limits.%d.tmp" % os.getpid())
        with open(temporary, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        os.replace(temporary, destination)
    five = limits.get("five_hour")
    used = five.get("used_percentage") if isinstance(five, dict) else None
    if used is None:
        return FALLBACK
    return "Claude 5h: %d%% restante" % round(max(0.0, 100 - float(used)))

try:
    print(main())
except Exception:
    print(FALLBACK)
' 2>/dev/null) && [ -n "$line" ] && { printf '%s\n' "$line"; exit 0; }
fi

# Without python3, awk reads the input. It used to find "rate_limits" by searching the text and to cut the
# two objects out by counting braces, then took every space out of them. A text value with a brace, a quote or a space
# in it (the input also carries folder names, the model name, the session) gave a file that was not JSON, or another
# object altogether. Now the input is walked as JSON: texts are skipped as texts (with their escapes), "rate_limits" is
# the key of the outer object and no other, and what is saved is written again from the only values QuotaDesk reads:
# the percentage used (a number) and the renewal time (a number, or a text made of date characters only). Anything
# else in those objects is left out, so what is written is always valid JSON.
# LC_ALL=C: bytes, not characters. Every mark of JSON is plain ASCII, and what is copied out is ASCII too.
# First line of the answer: the "rate_limits" value to save (empty = the input has none). Second: the percentage left.
parsed=$(printf '%s' "$input" | LC_ALL=C awk '
function blank(i) { while (i <= n && index(" \t\r\n", substr(s, i, 1)) > 0) i++; return i }
# s[i] opens a text: the position after it closes (0 = it never does). TEXT is what is between the quotes, as written.
function text(i,    j, c) {
  j = i + 1
  while (j <= n) {
    c = substr(s, j, 1)
    if (c == "\\") j += 2
    else if (c == "\"") { TEXT = substr(s, i + 1, j - i - 1); return j + 1 }
    else j++
  }
  return 0
}
# The position after the value that starts at i (0 = broken input).
function value(i,    c, depth, j) {
  c = substr(s, i, 1)
  if (c == "\"") return text(i)
  if (c == "{" || c == "[") {
    depth = 0; j = i
    while (j <= n) {
      c = substr(s, j, 1)
      if (c == "\"") { j = text(j); if (j == 0) return 0; continue }
      if (c == "{" || c == "[") depth++
      else if (c == "}" || c == "]") { depth--; if (depth == 0) return j + 1 }
      j++
    }
    return 0
  }
  j = i
  while (j <= n && index(",}] \t\r\n", substr(s, j, 1)) == 0) j++
  return j > i ? j : 0
}
# s[i] opens an object: where the value of this key of it starts (0 = no such key), and in END_AT where it ends.
# Only the keys of this object itself are looked at; written twice, the last one counts (as python and the app do).
function member(i, key,    j, k, e, name, found) {
  found = 0
  if (substr(s, i, 1) != "{") return 0
  j = blank(i + 1)
  while (j <= n && substr(s, j, 1) == "\"") {
    k = text(j); if (k == 0) return 0
    name = TEXT
    k = blank(k); if (substr(s, k, 1) != ":") return 0
    k = blank(k + 1)
    e = value(k); if (e == 0) return 0
    if (name == key) { found = k; END_AT = e }
    j = blank(e)
    if (substr(s, j, 1) != ",") break
    j = blank(j + 1)
  }
  return found
}
# At most 40 characters and two digits of exponent: every one of them is a finite number.
function number(t) { return length(t) <= 40 && t ~ /^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9][0-9]?)?$/ }
# One window written again: {"used_percentage":N,"resets_at":T}, each part only when it is there and is what it should be.
function window(at,    p, t, out, k, name) {
  if (at == 0 || substr(s, at, 1) != "{") return "null"
  out = ""
  p = member(at, "used_percentage")
  if (p > 0) { t = substr(s, p, END_AT - p); if (number(t)) out = "\"used_percentage\":" t }
  for (k = 1; k <= 2; k++) {
    name = k == 1 ? "resetsAt" : "resets_at"
    p = member(at, name)
    if (p == 0) continue
    t = substr(s, p, END_AT - p)
    if (number(t) || t ~ /^"[0-9A-Za-z:.+ -]*"$/) out = out (out == "" ? "" : ",") "\"" name "\":" t
  }
  return "{" out "}"
}
{ s = s $0 " " }
END {
  n = length(s)
  limits = member(blank(1), "rate_limits")
  if (limits == 0 || substr(s, limits, 1) != "{") { print ""; print ""; exit }
  five = member(limits, "five_hour"); week = member(limits, "seven_day")
  print "{\"five_hour\":" window(five) ",\"seven_day\":" window(week) "}"
  used = ""
  if (five > 0 && substr(s, five, 1) == "{") { p = member(five, "used_percentage"); if (p > 0) used = substr(s, p, END_AT - p) }
  if (number(used)) {
    left = 100 - used; if (left < 0) left = 0
    printf "%.0f\n", left
  } else print ""
}' 2>/dev/null)

limits=$(printf '%s\n' "$parsed" | sed -n 1p)
left=$(printf '%s\n' "$parsed" | sed -n 2p)

if [ -n "$limits" ] && mkdir -p "$dir" 2>/dev/null; then
  destination="$dir/claude-limits.json"
  write=1
  if [ -f "$destination" ]; then
    old=$(cat "$destination" 2>/dev/null)
    tail=${old#*\"rate_limits\":}
    if [ "$tail" != "$old" ] && [ "$tail" = "$limits}" ]; then
      # Same limits: written again only when the file is 15 seconds old or more (GNU stat, then the BSD one of macOS).
      changed=$(stat -c %Y "$destination" 2>/dev/null || stat -f %m "$destination" 2>/dev/null)
      current=$(date +%s 2>/dev/null)
      case "${changed:-x}${current:-x}" in
        *[!0-9]*) ;;
        *) age=$((current - changed)); if [ "$age" -ge 0 ] && [ "$age" -lt 15 ]; then write=0; fi ;;
      esac
    fi
  fi
  if [ "$write" = 1 ]; then
    temporary="$dir/claude-limits.$$.tmp"
    printf '{"captured_at":"%s","rate_limits":%s}' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$limits" > "$temporary" 2>/dev/null &&
      mv -f "$temporary" "$destination" 2>/dev/null
  fi
fi

if [ -n "$left" ]; then
  printf 'Claude 5h: %s%% restante\n' "$left"
else
  printf '%s\n' "$fallback"
fi
