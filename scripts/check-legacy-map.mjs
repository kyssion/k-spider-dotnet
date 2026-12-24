// 以 MSTest 运行报告为依据，参数化测试按每一行而非方法名计数。
// 只处理本地受信测试进程的 TRX 格式。缺失属性、格式变动或零用例一律失败。
import { readFileSync, readdirSync } from "node:fs";

const read = (file) => readFileSync(file, "utf8");
const root = new URL("../", import.meta.url);
const xml = read(process.argv[2]);
const doc = read(new URL("docs/30-guides/legacy-tests.md", root));
const entities = { quot: '"', apos: "'", lt: "<", gt: ">", amp: "&" };
function field(tag, key) {
  const value = tag.match(new RegExp('\\s' + key + '="([^"]+)"'))?.[1];
  if (!value) throw Error("TRX 缺少字段 " + key);
  return value.replace(/&(quot|apos|lt|gt|amp);/g, (_, name) => entities[name]);
}
const seen = new Set();
for (const [, unit, method] of xml.matchAll(/<UnitTest\b([^>]+)>\s*<Execution\b[^>]*\/>\s*<TestMethod\b([^>]+)\/>/g)) {
  const key = field(method, "className").split(".").at(-1) + "." + field(unit, "name");
  if (seen.has(key)) throw Error("运行报告中用例身份重复 " + key);
  seen.add(key);
}
const count = seen.size;
if (count < 227 || count !== (xml.match(/<UnitTestResult\b/g) ?? []).length)
  throw Error("v1 报告缺失用例或报告结构改变，请核实完整门禁");

// 对照目标限当前 v2 测试源文件，防止方法改名后留下失效索引。
const methods = new Set();
const tests = new URL("tests/", root);
for (const path of readdirSync(tests, { recursive: true })) {
  if (!path.endsWith(".cs") || /(^|[\\/])(bin|obj)[\\/]/.test(path)) continue;
  const source = read(new URL(path, tests));
  const type = source.match(/\bclass\s+(\w+Tests)\b/)?.[1];
  for (const [, name] of source.matchAll(/\bpublic\s+(?:async\s+)?(?:void|Task)\s+(\w+)\s*\(/g))
    methods.add(type + "." + name);
}
let linked = 0;
for (const row of doc.split(/\r?\n/).filter((line) => line.startsWith("| `"))) {
  const cells = row.match(/^\| `([^`]+)` \| (?:—|`([^`]+)`) \| [^|]+ \|$/);
  if (!cells || !seen.delete(cells[1])) throw Error("格式错误、重复或多余对照 " + row);
  if (cells[2]) {
    if (!methods.has(cells[2])) throw Error("v2 对照目标缺失 " + cells[2]);
    linked++;
  }
}
if (seen.size) throw Error("缺少 v1 对照 " + [...seen].join("、"));
console.log(`v1 逐例核对 ${count} 项，其中 ${linked} 项有 v2 对照，${count - linked} 项单独保留`);
