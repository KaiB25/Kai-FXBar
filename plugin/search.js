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
  const KIND_PREFIX = { v: "vfx", a: "afx", t: "vtr", p: "preset", x: "atr" };

  function parseQuery(raw) {
    const text = String(raw || "");
    const match = /^\s*([vatpx]):\s*(.*)$/i.exec(text);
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

  // Grouped list for the popup grid: [{ item, score, favorite, hidden, section }] in display order.
  // Transitions come first, then video effects, then audio effects; inside a kind, folders are ordered by
  // their best match (alphabetically when browsing). With an empty query, favourites and recents lead.
  const KIND_RANK = { vtr: 0, atr: 0.5, preset: 1, vfx: 2, afx: 3 };
  const KIND_TITLE = { vtr: "Transition", atr: "Audio Transition", vfx: "Video", afx: "Audio", preset: "Preset" };

  function browse(items, rawQuery, state, options) {
    const opts = options || {};
    const parsed = parseQuery(rawQuery);
    const kind = parsed.kind || state.kindFilter || null;
    const favorites = state.favorites || new Set();
    const hidden = state.hidden || new Set();
    const recents = state.recents || [];
    const empty = !norm(parsed.text);
    const out = [];
    const seen = new Set();
    const entry = (item, score, section) => ({ item, score, favorite: favorites.has(item.key), hidden: hidden.has(item.key), section });
    const visible = (item) => (!kind || item.kind === kind) && (state.showHidden || !hidden.has(item.key));
    const sectionOf = (item) => KIND_TITLE[item.kind] + " · " + (item.group || "Khác");

    if (empty) {
      const favs = items.filter((item) => favorites.has(item.key) && visible(item))
        .sort((a, b) => KIND_RANK[a.kind] - KIND_RANK[b.kind] || a.name.localeCompare(b.name));
      for (const item of favs) { out.push(entry(item, 1, "★ Yêu thích")); seen.add(item.key); }
      const byKey = new Map(items.map((item) => [item.key, item]));
      for (const key of recents.slice(0, opts.recentLimit || 8)) {
        const item = byKey.get(key);
        if (item && visible(item) && !seen.has(key)) { out.push(entry(item, 1, "Dùng gần đây")); seen.add(key); }
      }
      const rest = items.filter((item) => visible(item))
        .sort((a, b) => KIND_RANK[a.kind] - KIND_RANK[b.kind] || folderRank(a.group) - folderRank(b.group) ||
          String(a.group).localeCompare(String(b.group)) || a.name.localeCompare(b.name));
      for (const item of rest) out.push(entry(item, 1, sectionOf(item)));
      return out.slice(0, opts.limit || 600);
    }

    const scored = [];
    for (const item of items) {
      if (!visible(item)) continue;
      let score = Math.max(scoreName(item.name, parsed.text), item.alias ? scoreName(item.alias, parsed.text) - 5 : 0);
      if (!score) continue;
      if (favorites.has(item.key)) score += 150;
      const recent = recents.indexOf(item.key);
      if (recent >= 0) score += Math.max(10, 100 - recent * 5);
      scored.push({ item, score });
    }
    // Drop loose subsequence matches when there are real ones.
    const best = scored.reduce((max, s) => Math.max(max, s.score), 0);
    const kept = best >= 600 ? scored.filter((s) => s.score >= 300) : scored;
    const sections = new Map();
    for (const s of kept) {
      const title = sectionOf(s.item);
      if (!sections.has(title)) sections.set(title, { title, rank: KIND_RANK[s.item.kind], best: 0, list: [] });
      const section = sections.get(title);
      section.list.push(s);
      section.best = Math.max(section.best, s.score);
    }
    const ordered = [...sections.values()].sort((a, b) => a.rank - b.rank || b.best - a.best || a.title.localeCompare(b.title));
    for (const section of ordered) {
      section.list.sort((a, b) => b.score - a.score || a.item.name.length - b.item.name.length || a.item.name.localeCompare(b.item.name));
      for (const s of section.list) out.push(entry(s.item, s.score, section.title));
    }
    return out.slice(0, opts.limit || 600);
  }

  // Folders like "Obsolete" go last.
  function folderRank(group) {
    return /obsolete|khác/i.test(String(group || "")) ? 1 : 0;
  }

  const api = { norm, words, scoreName, parseQuery, search, browse, prettyMatchName, tokenPrefixMatch };
  root.KaiSearch = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
