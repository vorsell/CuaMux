import { parentPort } from "node:worker_threads";
export type SearchJob = {
  flags: string;
  name?: string;
  value?: string;
  rows: [number, string, string][];
};
export type TextJob = {
  text: string;
  pattern: string;
  flags: string;
  skip: number;
  limit: number;
};

// Return bounded UTF-16 ranges only. The caller maps them to Unicode positions.
function ranges(job: TextJob) {
  const found: number[] = [];
  let index = 0;
  for (const hit of job.text.matchAll(
    new RegExp(job.pattern, job.flags + "g"),
  )) {
    if (index++ < job.skip) continue;
    found.push(hit.index, hit.index + hit[0].length);
    if (found.length >= (job.limit + 1) * 2) break;
  }
  return found;
}
parentPort!.on("message", (job: SearchJob | TextJob) => {
  if ("text" in job) {
    parentPort!.postMessage(ranges(job));
    return;
  }
  const { flags, name, value, rows } = job;
  const names = name === undefined ? null : new RegExp(name, flags);
  const values = value === undefined ? null : new RegExp(value, flags);
  const hits: number[] = [];
  for (const [i, n, v] of rows)
    if ((!names || names.test(n)) && (!values || values.test(v))) hits.push(i);
  parentPort!.postMessage(hits);
});
