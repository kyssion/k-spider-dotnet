// 只能由独立发布演练传入私有库和回环端口。采集请求均通过真实 worker 及其域名和限频检查。
import { readFileSync } from "node:fs";
import { setTimeout as wait } from "node:timers/promises";

const base = process.env.LIVE_BASE_URL;
if (
  !/^http:\/\/127\.0\.0\.1:\d+$/.test(base) ||
  !process.env.PGHOST?.startsWith("/tmp/k-spider-rehearsal.")
) {
  throw Error("需要本机发布演练环境");
}
const presets = JSON.parse(
  readFileSync(
    new URL("../web/src/features/channels/news-presets.json", import.meta.url),
  ),
);
async function request(path, data) {
  const response = await fetch(base + "/api/" + path, {
    method: data === undefined ? "GET" : "POST",
    body: data === undefined ? undefined : JSON.stringify(data),
    headers: { "Content-Type": "application/json" },
    redirect: "error",
    signal: AbortSignal.timeout(10000),
  });
  if (!response.ok) throw Error("管理请求失败 " + response.status);
  return response.json();
}
const category = await request("channel-categories", {
  name: "实站核对",
  sortNo: 0,
  status: "active",
});
for (const code of ["sina", "nbd", "csrc", "ths"]) {
  const item = presets[code];
  // 固定单条、单页，不允许自动调度。失败立即取消旧任务，避免后台重派。
  const { page_url, ...crawl } = item.rule;
  const { id } = await request("channels", {
    categoryId: category.id,
    channelName: item.name,
    sourceAdapter: item.source,
    detailAdapter: item.detail,
    writeMode: "skip",
    status: "active",
    scheduleJson: "{}",
    extraJson: JSON.stringify({
      crawl: {
        ...crawl,
        max_pages: 1,
        batch_limit: 1,
        interval_ms: 2000,
        timeout_seconds: 15,
      },
    }),
  });
  const { taskId } = await request("channels/" + id + "/run", {});
  let passed = false;
  for (let i = 0; i < 55; i++) {
    await wait(1000);
    const task = await request("tasks/" + taskId);
    if (["pushing", "pushed", "running"].includes(task.status)) continue;
    if (task.status !== "success") {
      console.error(
        item.name,
        task.status,
        JSON.parse(task.extraJson).last_error,
      );
      break;
    }
    const articles = await request("articles?channelId=" + id);
    if (!articles.items.length) continue;
    const article = await request("articles/" + articles.items[0].id);
    const channel = (await request("operations")).channels.find(
      (c) => c.channelId === id,
    );
    passed =
      article.inputState === "current" &&
      article.status === "success" &&
      article.title?.trim().length > 0 &&
      article.body?.trim().length > 0 &&
      channel.added === 1 &&
      channel.reportTaskId === taskId &&
      new URL(article.sourceUrl).host ===
        (crawl.detail_host ?? new URL(crawl.list_url).host);
    console.log(
      item.name,
      "任务",
      taskId,
      "发现",
      channel.discovered,
      "新增",
      channel.added,
      "加工",
      article.status,
      "标题字数",
      article.title?.length,
      "正文字数",
      article.body?.length,
    );
    break;
  }
  if (!passed) {
    process.exitCode = 1;
    const result = await fetch(base + "/api/tasks/" + taskId + "/cancel", {
      method: "POST",
      redirect: "error",
      signal: AbortSignal.timeout(5000),
    });
    console.error(item.name, "本次未通过，停止本渠道，取消响应", result.status);
  }
}
