# JSON 文章采集与加工

> 状态：已实现
> 最后更新：2026-12-26
> 关联 ADR：[0045-json-article-sources.md](../20-adr/0045-json-article-sources.md)

## 目标

用两个独立来源验证 JSON 稿件从发现到阅读可以共用当前管线。

## 非目标

不访问外站、不自动开通渠道、不抓取付费预览、不扩展历史游标。

## 用户场景

操作员按节点能力选择预设，试采免费文章，重放后仍可核对同一原稿。

## 契约

见 [crawler.md](../10-architecture/crawler.md)「配对 JSON 文章」和 [process.md](../10-architecture/process.md)「结构与约定」。

## 验收标准

- [x] 两组预设可保存，错误配对、缺能力与缺域名不能执行。
- [x] 登记响应经过真实采集与保存，重复发现按键去重，列表条目和详情字节可核对。
- [x] 付费、异常业务状态、错稿和空稿不能形成成功详情。
- [x] 两来源加工与重放可复现，原有 HTML 判据保持有效。

## 边界与异常

仅验证登记的首页及匹配稿件。站点可达性、访问条件和实时字段变化不在本轮结论内。

## 验收结论

2026-12-26，本机使用 [TestData/README.md](../../src/k-spider-test/TestData/README.md) 登记的首页和详情验收。见闻首页 30 项中 28 项满足免费判据，按稿号去重后 10 条。东方财富首页 20 条对应 20 个稿号。每站只核对一篇配套的完整详情，未将首页数量作为可读篇数。

- [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 和 [AdapterCatalogApiTests.cs](../../tests/k-spider-admin-tests/AdapterCatalogApiTests.cs) 核对表单、配对、同一节点和域名限制。
- [JsonNewsTests.cs](../../tests/k-spider-crawler-tests/JsonNewsTests.cs) 核对原始列表片段、规范地址、预览、错稿、业务错误、重复字段与隐藏正文。[JsonNewsTests.cs](../../tests/k-spider-process-tests/JsonNewsTests.cs) 核对标题、首末段与重放输入校验。
- [JsonNewsLiveTests.cs](../../tests/k-spider-crawler-tests/JsonNewsLiveTests.cs) 仅替换外站响应，复用现有派发快照、资源队列、详情写入与失败计数。隔离库中重复发现同一稿件后核对原始字节和键，运行加工、重放、检索、阅读和渠道统计。第二站的差异限于配对能力、列表和详情字段、取稿地址及身份判据，未新增表、键格式或调度分支。
