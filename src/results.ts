import { randomUUID } from "node:crypto";
import { assert, int, str, type Obj, type Scope } from "./core.ts";
import { textHits, validateSearch, type RegexOptions } from "./tree-search.ts";

export type ResultConfig = {
  pageChars: number;
  cacheSeconds: number;
  maxResults: number;
  cacheMiB: number;
};
export type ResultScope = Scope & { delegation?: string };
type Entry = ResultScope & {
  resultId: string;
  action: string;
  text: string;
  length: number;
  pageChars: number;
  bytes: number;
  used: number;
};
function lengthOf(text: string) {
  let n = 0;
  for (const _ of text) n++;
  return n;
}
// Slice by code point, without expanding a large result into an array of characters.
function part(text: string, start: number, size: number) {
  let i = 0;
  const advance = (n: number) => {
    while (n-- > 0 && i < text.length)
      i += text.codePointAt(i)! > 0xffff ? 2 : 1;
    return i;
  };
  const begin = advance(start);
  return text.slice(begin, advance(size));
}
function detail(e: Entry) {
  return {
    resultId: e.resultId,
    action: e.action,
    totalChars: e.length,
    pageChars: e.pageChars,
    totalPages: Math.max(1, Math.ceil(e.length / e.pageChars)),
  };
}
function read(e: Entry, q: Obj) {
  const base = detail(e);
  const page = int(q.page ?? 1, 1, base.totalPages);
  const first = (page - 1) * e.pageChars;
  const pageLength = Math.min(e.pageChars, e.length - first);
  const offset = int(q.offset ?? 0, 0, pageLength);
  const count = Math.min(
    pageLength - offset,
    int(q.count ?? (pageLength || 1), 1, 0x7fffffff),
  );
  return {
    ...base,
    page,
    offset,
    count,
    pageLength,
    text: part(e.text, first + offset, count),
    nextOffset: offset + count < pageLength ? offset + count : undefined,
    nextPage: page < base.totalPages ? page + 1 : undefined,
  };
}

async function search(e: Entry, q: Obj, policy: RegexOptions, end: number) {
  const term = str(q.search, 4096);
  const skip = int(q.skip ?? 0, 0, e.length + 1);
  const slice = q.page === undefined ? undefined : read(e, q);
  assert(
    slice || (q.offset === undefined && q.count === undefined),
    "SEARCH_PAGE_REQUIRED",
  );
  const text = slice?.text ?? e.text;
  const first = slice ? (slice.page - 1) * e.pageChars + slice.offset : 0;
  validateSearch(
    {
      action: "find",
      name: term,
      regex: q.regex,
      caseSensitive: q.caseSensitive,
    },
    policy.maxRegexLength,
  );
  const pattern = q.regex ? term : term.replace(/[.*+?^$()|[\]\\]/g, "\\$&");
  const ranges = await textHits(
    { pattern, text, flags: q.caseSensitive ? "u" : "iu", skip, limit: 50 },
    policy.regexTimeoutMs,
    end,
  );
  const hits: Obj[] = [];
  let position = first,
    cursor = 0,
    budget = e.pageChars;
  for (let i = 0; i < ranges.length && hits.length < 50; i += 2) {
    const start = ranges[i],
      stop = ranges[i + 1];
    position += lengthOf(text.slice(cursor, start));
    const length = lengthOf(text.slice(start, stop));
    const hit = {
      page: Math.floor(position / e.pageChars) + 1,
      offset: position % e.pageChars,
      length,
      text: part(text.slice(start, stop), 0, Math.min(160, e.pageChars)),
    };
    budget -= JSON.stringify(hit).length + 1;
    if (budget < 0 && hits.length) break;
    hits.push(hit);
    cursor = stop;
    position += length;
  }
  return {
    ...detail(e),
    page: slice?.page,
    skip,
    hits,
    nextSkip: ranges.length > hits.length * 2 ? skip + hits.length : undefined,
  };
}

const same = (e: Entry, scope: ResultScope) =>
  e.owner === scope.owner &&
  e.context === scope.context &&
  (!e.delegation || e.delegation === scope.delegation);
export class Results {
  private entries = new Map<string, Entry>();
  private bytes = 0;
  private config: ResultConfig;
  private regex: RegexOptions;
  private clock: () => number;
  constructor(config: ResultConfig, regex: RegexOptions, clock = Date.now) {
    int(config.pageChars, 256, 100000);
    int(config.cacheSeconds, 1, 86400);
    int(config.maxResults, 1, 100);
    int(config.cacheMiB, 1, 512);
    this.config = config;
    this.regex = regex;
    this.clock = clock;
  }
  private remove(e: Entry) {
    this.entries.delete(e.resultId);
    this.bytes -= e.bytes;
  }
  purge(scope: Scope) {
    for (const entry of this.entries.values())
      if (entry.owner === scope.owner && entry.context === scope.context)
        this.remove(entry);
  }
  sweep() {
    const before = this.clock() - this.config.cacheSeconds * 1000;
    for (const e of this.entries.values()) {
      if (e.used > before) break;
      this.remove(e);
    }
  }
  save(scope: ResultScope, action: string, text: string, force = false) {
    const { pageChars, cacheMiB, maxResults } = this.config;
    const length = lengthOf(text);
    if (!force && length <= pageChars) return;
    const bytes = text.length * 2 + 512;
    const limit = cacheMiB * 1048576;
    // Capacity failure after a successful operation must not invite a retry.
    if (bytes > limit)
      return {
        cached: false,
        reason: "RESULT_TOO_LARGE",
        totalChars: length,
        text: part(text, 0, pageChars),
      };
    this.sweep();
    const own = [...this.entries.values()].filter((e) => same(e, scope));
    if (own.length >= maxResults) this.remove(own[0]);
    while (this.bytes + bytes > limit)
      this.remove(this.entries.values().next().value!);
    const resultId = "r-" + randomUUID();
    const e = {
      owner: scope.owner,
      context: scope.context,
      delegation: scope.delegation,
      resultId,
      action,
      text,
      length,
      pageChars,
      bytes,
      used: this.clock(),
    };
    this.entries.set(resultId, e);
    this.bytes += bytes;
    return read(e, {});
  }
  async request(scope: ResultScope, q: Obj, end: number) {
    this.sweep();
    const own = () => [...this.entries.values()].filter((e) => same(e, scope));
    const options = [
      "page",
      "offset",
      "count",
      "search",
      "skip",
      "regex",
      "caseSensitive",
    ];
    const selection = options.some((k) => q[k] !== undefined);
    if (q.clear !== undefined || q.drop !== undefined) {
      assert(
        !selection &&
          q.id === undefined &&
          (q.clear === true
            ? q.drop === undefined
            : q.clear === undefined && !!str(q.drop)),
        "BAD_RESULT_OPTIONS",
      );
      const rows = own().filter((e) => q.clear || q.drop === e.resultId);
      assert(q.clear || rows.length, "RESULT_NOT_FOUND");
      for (const e of rows) this.remove(e);
      return { removed: rows.length };
    }
    if (q.id === undefined) {
      assert(!selection, "RESULT_ID_REQUIRED");
      return { results: own().reverse().map(detail) };
    }
    const e = this.entries.get(str(q.id));
    assert(e && same(e, scope), "RESULT_NOT_FOUND");
    const out =
      q.search === undefined ? read(e, q) : await search(e, q, this.regex, end);
    assert(
      q.search !== undefined ||
        (q.skip === undefined &&
          q.regex === undefined &&
          q.caseSensitive === undefined),
      "SEARCH_REQUIRED",
    );
    assert(this.entries.get(e.resultId) === e, "RESULT_NOT_FOUND");
    this.entries.delete(e.resultId);
    e.used = this.clock();
    this.entries.set(e.resultId, e);
    return out;
  }
}
