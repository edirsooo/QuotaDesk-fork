const esc = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const webLink = s => /^https?:\/\//i.test(s);
const localLink = s => /^[a-z]:[\\/]|^file:\/\/\//i.test(s) || !/^[#\/\\]|:/.test(s.replace(/:\d+$/, ""));

function linkTarget(text, start) {
  let raw, end;
  if (text[start] === "<") {
    end = text.indexOf(">", start + 1);
    if (end < 0) return null;
    raw = text.slice(start + 1, end++);
    const close = text.slice(end).match(/^(?:\s+"[^"]*")?\s*\)/);
    if (!close) return null;
    end += close[0].length - 1;
  } else {
    let depth = 0;
    for (end = start; end < text.length; end++) {
      if (text[end] === "(") depth++;
      if (text[end] === ")") {
        if (depth === 0) break;
        depth--;
      }
    }
    if (end === text.length) return null;
    raw = text.slice(start, end).replace(/\s+"[^"]*"$/, "").trim();
  }
  return raw ? { raw, end: end + 1 } : null;
}

function inline(s, label = false) {
  const keep = [];
  function stash(html) {
    keep.push(html);
    return "\u0001" + (keep.length - 1) + "\u0001";
  }
  s = s.replace(/\u0001/g, "");
  const tokens = label ? /\x60([^\x60\n]+)\x60/g : /\x60([^\x60\n]+)\x60|\[([^\]\n]+)\]\(/g;
  let start = 0, text = "", match;
  while ((match = tokens.exec(s))) {
    const target = match[1] === undefined ? linkTarget(s, tokens.lastIndex) : null;
    if (match[1] === undefined && !target) continue;
    text += esc(s.slice(start, match.index));
    if (match[1] !== undefined) text += stash("<code>" + esc(match[1]) + "</code>");
    else {
      const caption = inline(match[2], true);
      const path = esc(target.raw);
      if (webLink(target.raw)) text += stash('<a href="' + path + '">' + caption + "</a>");
      else if (localLink(target.raw)) text += stash('<a class="local-path" href="#" data-path="' + path + '" title="' + path + '">' + caption + "</a>");
      else text += stash('<code title="' + path + '">' + caption + "</code>");
      tokens.lastIndex = target.end;
    }
    start = tokens.lastIndex;
  }
  text += esc(s.slice(start));
  if (!label) text = text.replace(/(^|[\s(])(https?:\/\/[^\s<)\u0001]+?)(?=[.,;:!?]?(?:[\s<)\u0001]|$))/gi, (_, lead, url) =>
    lead + stash('<a href="' + url + '">' + url + "</a>"));
  text = text.replace(/\*\*([^*\n]+)\*\*/g, "<b>$1</b>").replace(/__([^_\n]+)__/g, "<b>$1</b>");
  text = text.replace(/(^|[^*\w])\*([^*\n]+)\*(?!\w)/g, "$1<i>$2</i>").replace(/~~([^~\n]+)~~/g, "<s>$1</s>");
  return text.replace(/\u0001(\d+)\u0001/g, (_, i) => keep[+i]);
}
function markdown(src, withLines = false, offset = 0) {
  const lines = src.replace(/\r/g, "").split("\n");
  let out = "", i = 0, para = [];
  const at = index => withLines ? ' data-line="' + (offset + index + 1) + '"' : "";
  const mark = (html, index) => withLines ? "<span" + at(index) + ">" + html + "</span>" : html;
  const flush = () => { if (para.length) { out += "<p>" + para.join("<br>") + "</p>"; para = []; } };
  const cells = l => l.trim().replace(/^\||\|$/g, "").split("|").map(c => c.trim());
  while (i < lines.length) {
    const line = lines[i];
    let m;
    if ((m = line.match(/^\s*(```|~~~)\s*([\w+#.-]*)/))) {
      flush();
      const fence = i, body = []; i++;
      while (i < lines.length && !lines[i].trim().startsWith(m[1])) body.push(mark(esc(lines[i]), i++));
      i++;
      out += `<pre${at(fence)}><button class="copy">copiar</button><code>${body.join("\n")}</code></pre>`;
      continue;
    }
    if (/^\s*$/.test(line)) { flush(); i++; continue; }
    if ((m = line.match(/^(#{1,6})\s+(.*)$/))) { flush(); const h = Math.min(4, m[1].length); out += `<h${h}${at(i)}>${inline(m[2])}</h${h}>`; i++; continue; }
    if (/^\s*([-*_])\s*\1\s*\1[\s\-*_]*$/.test(line)) { flush(); out += "<hr" + at(i) + ">"; i++; continue; }
    if (/^\s*>/.test(line)) {
      flush(); const first = i, q = [];
      while (i < lines.length && /^\s*>/.test(lines[i])) q.push(lines[i++].replace(/^\s*>\s?/, ""));
      // GitHub's alerts ("> [!CAUTION]"): the mark becomes a title on the same line, so the line numbers stay.
      const alert = q[0].match(/^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*$/i);
      if (alert) q[0] = "**" + { NOTE: "Nota", TIP: "Dica", IMPORTANT: "Importante", WARNING: "Atenção", CAUTION: "Cuidado" }[alert[1].toUpperCase()] + "**";
      out += "<blockquote>" + markdown(q.join("\n"), withLines, offset + first) + "</blockquote>"; continue;
    }
    if (line.includes("|") && i + 1 < lines.length && /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$/.test(lines[i + 1])) {
      flush();
      let t = "<table><thead><tr" + at(i) + ">" + cells(line).map(c => "<th>" + inline(c) + "</th>").join("") + "</tr></thead><tbody>";
      i += 2;
      while (i < lines.length && lines[i].includes("|") && lines[i].trim()) t += "<tr" + at(i) + ">" + cells(lines[i++]).map(c => "<td>" + inline(c) + "</td>").join("") + "</tr>";
      out += t + "</tbody></table>"; continue;
    }
    if ((m = line.match(/^(\s*)([-*+]|\d+[.)])\s+(.*)$/))) {
      flush();
      const stack = [];   // open lists: {indent, tag}
      while (i < lines.length) {
        const l = lines[i], k = l.match(/^(\s*)([-*+]|\d+[.)])\s+(.*)$/);
        if (!k) {
          if (/^\s*$/.test(l)) { if (i + 1 < lines.length && /^\s*([-*+]|\d+[.)])\s+/.test(lines[i + 1])) { i++; continue; } break; }
          if (/^\s{2,}\S/.test(l) && stack.length) { out += "<br>" + mark(inline(l.trim()), i); i++; continue; }
          break;
        }
        const indent = k[1].length, tag = /\d/.test(k[2]) ? "ol" : "ul";
        while (stack.length && indent < stack[stack.length - 1].indent) out += "</li></" + stack.pop().tag + ">";
        if (!stack.length || indent > stack[stack.length - 1].indent) { out += "<" + tag + ">"; stack.push({ indent, tag }); }
        else out += "</li>";
        out += "<li" + at(i) + ">" + inline(k[3]);
        i++;
      }
      while (stack.length) out += "</li></" + stack.pop().tag + ">";
      continue;
    }
    para.push(mark(inline(line), i)); i++;
  }
  flush();
  return out;
}
