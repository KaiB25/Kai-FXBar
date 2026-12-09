// Kai-FXBar search: pure functions, shared by the UXP panel and the node tests.
(function (root) {
  "use strict";

  function norm(text) {
    return String(text || "").toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
  }

  function words(text) {
    const value = norm(text);
    return value ? value.split(" ") : [];
  }

  // "w s" -> Warp Stabilizer: every query token is the prefix of a later word, in order.
  // Returns the number of skipped words, or -1 when it does not match.
  function tokenPrefixMatch(tokens, nameWords) {
    let index = 0, skipped = 0;
    for (const token of tokens) {
      let found = false;
      while (index < nameWords.length) {
        const word = nameWords[index++];
        if (word.startsWith(token)) { found = true; break; }
        skipped++;
      }
      if (!found) return -1;
    }
    return skipped;
  }

  // Ordered subsequence ("gsblr" -> Gaussian Blur). Returns gap count, or -1.
  function subsequence(query, text) {
    let position = -1, gaps = 0;
    for (const char of query) {
      const next = text.indexOf(char, position + 1);
      if (next < 0) return -1;
      if (position >= 0) gaps += next - position - 1;
      position = next;
    }
    return gaps;
  }

  // Score one name against a normalized query. 0 means no match.
  function scoreName(name, query) {
    const q = norm(query);
    if (!q) return 1;
    const n = norm(name);
    if (!n) return 0;
    if (n === q) return 1000;
    if (n.startsWith(q)) return 900 - Math.min(100, n.length - q.length);
    const nameWords = n.split(" ");
    const tokens = q.split(" ");
    if (tokens.length > 1) {
      const skipped = tokenPrefixMatch(tokens, nameWords);
      if (skipped >= 0) return 820 - skipped * 25 - Math.min(50, nameWords.length - tokens.length);
    } else {
      const initials = nameWords.map((word) => word[0]).join("");
      if (q.length >= 2 && initials.startsWith(q)) return 780 - Math.min(50, initials.length - q.length);
      if (nameWords.some((word) => word.startsWith(q))) return 700 - Math.min(80, n.length - q.length);
    }
    const at = n.indexOf(q);
    if (at >= 0) return 600 - Math.min(80, at);
    const compact = n.replace(/ /g, "");
    const gaps = subsequence(q.replace(/ /g, ""), compact);
    if (gaps >= 0 && q.replace(/ /g, "").length >= 2) return Math.max(50, 300 - gaps * 10);
    return 0;
  }

  // Filter prefixes: "v:" video effects, "a:" audio effects, "t:" transitions, "p:" presets.
  const KIND_PREFIX = { v: "vfx", a: "afx", t: "vtr", p: "preset" };

  function parseQuery(raw) {
    const text = String(raw || "");
    const match = /^\s*([vatp]):\s*(.*)$/i.exec(text);
    if (match) return { kind: KIND_PREFIX[match[1].toLowerCase()], text: match[2] };
    return { kind: null, text };
  }

  // items: [{ key, kind, name, alias? }]; state: { favorites:Set, hidden:Set, recents:[key], kindFilter, showHidden }
  function search(items, rawQuery, state, limit) {
    const parsed = parseQuery(rawQuery);
    const kind = parsed.kind || state.kindFilter || null;
    const favorites = state.favorites || new Set();
    const hidden = state.hidden || new Set();
    const recents = state.recents || [];
    const recentRank = new Map(recents.map((key, index) => [key, index]));
    const empty = !norm(parsed.text);
    const results = [];
    for (const item of items) {
      if (kind && item.kind !== kind) continue;
      const isHidden = hidden.has(item.key);
      if (isHidden && !state.showHidden) continue;
      const isFavorite = favorites.has(item.key);
      let score;
      if (empty) {
        if (!isFavorite && !recentRank.has(item.key) && !state.showHidden) continue;
        score = 1;
      } else {
        score = Math.max(scoreName(item.name, parsed.text), item.alias ? scoreName(item.alias, parsed.text) - 5 : 0);
        if (!score) continue;
      }
      if (isFavorite) score += 150;
      if (recentRank.has(item.key)) score += Math.max(10, 100 - recentRank.get(item.key) * 5);
      results.push({ item, score, favorite: isFavorite, hidden: isHidden });
    }
    results.sort((a, b) => b.score - a.score || a.item.name.length - b.item.name.length || a.item.name.localeCompare(b.item.name));
    return results.slice(0, limit || 60);
  }

  // "ADBE Cross Dissolve New" -> "Cross Dissolve"
  function prettyMatchName(matchName) {
    let name = String(matchName || "");
    name = name.replace(/^(AE|PR)\./, "").replace(/^ADBE[\s_]+/i, "");
    name = name.replace(/\s+New$/i, "");
    name = name.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/_/g, " ").replace(/\s+/g, " ").trim();
    return name || String(matchName || "");
  }

  const api = { norm, words, scoreName, parseQuery, search, prettyMatchName, tokenPrefixMatch };
  root.KaiSearch = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
